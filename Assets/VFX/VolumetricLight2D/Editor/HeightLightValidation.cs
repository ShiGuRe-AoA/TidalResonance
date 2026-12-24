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

        [MenuItem("Tools/Tidal Resonance/验证草地投影")]
        internal static void CheckGrass()
        {
            const int size = 128;
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath);
            Check(shader && shader.isSupported, "Height light shader unavailable");
            var previous = RenderTexture.active;
            bool async = ShaderUtil.allowAsyncCompilation;
            using var coverage = new MapCoverage { shader = shader };
            var settings = new HeightLightSettings();
            using var renderer = new HeightLightRenderer(settings, coverage);
            var m = renderer.material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            var target = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var pixels = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            var shadow = new Texture2D(1, 2, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
            var tiles = new Texture2D(2, 1, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
            var receiver = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                // Identical step masks for the two lights. The left half is plain ground.
                shadow.SetPixels(new[] { Color.black, Color.red });
                tiles.SetPixels(new[] { Color.red, new Color(1, .25f, 0) });
                receiver.SetPixel(0, 0, Color.clear);
                shadow.Apply();
                tiles.Apply();
                receiver.Apply();
                m.SetTexture("_Receivers", receiver);
                m.SetTexture("_MapMask", tiles);
                m.SetTexture("_ShadowMask", shadow);
                m.SetTexture("_TRPointHorizontal", shadow);
                m.SetVector("_Control", new Vector4(1, 0, 2, 1));
                m.SetVector("_PointRect", new Vector4(.64f, .64f, .64f, .64f));
                m.SetVector("_PointLight", new Vector4(.64f, .64f, 1, 5));
                m.SetFloat("_PointDebug", 1);
                foreach (string name in new[] { "_MapUV", "_PointWindow" })
                    m.SetVector(name, new Vector4(0, 0, 1, 1));
                using var cmd = new CommandBuffer();
                Color32[] Sample(bool point = false, float x = 0)
                {
                    renderer.BindGrass(true);
                    m.SetVector("_RayBounds", new Vector4(x, 0, 1.28f, 1.28f));
                    if (!point) Graphics.Blit(Texture2D.blackTexture, target, m, 0);
                    else
                    {
                        cmd.Clear();
                        cmd.SetRenderTarget(target);
                        cmd.ClearRenderTarget(false, true, Color.clear);
                        cmd.DrawProcedural(Matrix4x4.identity, m, m.FindPass("pointSoft"), MeshTopology.Triangles, 6);
                        Graphics.ExecuteCommandBuffer(cmd);
                    }
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                    return pixels.GetPixels32();
                }

                settings.grassHeight = 0;
                var flat = Sample();
                settings.grassHeight = 4;
                settings.grassTips = false;
                settings.grassWidth = 1;
                var thin = Sample();
                settings.grassWidth = 4;
                var edge = Sample();
                var saved = JsonUtility.FromJson<HeightLightSettings>(JsonUtility.ToJson(settings));
                Check(saved.grassWidth == 4 && saved.grassHeight == 4, "Grass dimensions lost on save");
                settings.grassTips = true;
                var grass = Sample();
                var point = Sample(true);
                var moved = Sample(false, .08f);
                int changed = 0, tips = 0, thinTransitions = 0, wideTransitions = 0;
                for (int i = 0; i < grass.Length; ++i)
                {
                    int x = i % size, y = i / size;
                    if (x > size / 2)
                    {
                        if (thin[i].r != thin[i - 1].r) ++thinTransitions;
                        if (edge[i].r != edge[i - 1].r) ++wideTransitions;
                    }
                    if (x < size / 2) Check(grass[i].r == flat[i].r, "Grass leaked onto plain ground");
                    if (edge[i].r != flat[i].r)
                    {
                        Check(y >= 64 && y < 68, "Blade exceeds its configured height");
                        ++changed;
                    }
                    if (grass[i].r > edge[i].r) ++tips;
                    if (x >= 72 && x < 118) Check(moved[i].r == grass[i + 8].r, "Grass moved with camera");
                    Check(point[i].r + grass[i].r == 255, "Point and sun masks disagree");
                }
                Check(changed > 10 && tips > 5, "Missing grass edge or tip transmission");
                Check(wideTransitions > 0 && wideTransitions < thinTransitions, "Wider blades should form longer runs");
                receiver.SetPixel(0, 0, Color.black); // nonzero owner on top of grass
                receiver.Apply();
                m.SetVector("_Sun", new Vector4(0, 0, 1, 1));
                m.SetTexture("_Normals", Texture2D.whiteTexture);
                var raised = Sample();
                settings.grassHeight = 0;
                var reference = Sample();
                Check(reference[reference.Length - 1].r > 0, "Elevated receiver missing");
                for (int i = 0; i < raised.Length; ++i)
                    Check(raised[i].r == reference[i].r, "Grass leaked onto elevated object");
                Check(!ShaderUtil.ShaderHasError(shader), "Grass shader compilation failed");
                Debug.Log($"[GrassShadow] OK edge={changed} tips={tips} transitions={thinTransitions}/{wideTransitions}");
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = async;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                foreach (var texture in new[] { pixels, shadow, tiles, receiver })
                    UnityEngine.Object.DestroyImmediate(texture);
            }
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

        [MenuItem("Tools/Tidal Resonance/验证多边形雾区")]
        private static void CheckFogMap()
        {
            var legacy = new FogRegion { speed = .6f, density = .23f, coverage = .42f, refraction = .04f };
            legacy.parts.Add(new Rect(30, 30, 4, 4));
            var map = FogMap.Convert(legacy);
            var type = map.categories[0];
            Check(map.Valid() && map.areas.Count == 2 && type.speed == legacy.speed &&
                type.refraction == legacy.refraction && type.Active.density == legacy.density &&
                type.Active.coverage == legacy.coverage, "Legacy fog migration");
            var area = map.areas[0];
            area.vertices.Clear();
            area.vertices.AddRange(new[] { Vector2.zero, new Vector2(5,0), new Vector2(5,1),
                Vector2.one, new Vector2(1,5), new Vector2(0,5) });
            Check(area.Valid() && area.Contains(area.Interior()) && !area.Contains(new Vector2(2,2)), "Concave fog area");
            area.vertices.Reverse();
            Check(area.Contains(Vector2.one) && area.Contains(new Vector2(.5f,4)), "Reversed fog outline");
            type.variants.Add(new FogVariant { name = "薄雾", density = .12f });
            type.breakupRange = new Vector2(.12f, .66f);
            type.edgeDensity = AnimationCurve.Linear(0, 1, 1, 0);
            type.edgeCoverage = AnimationCurve.EaseInOut(0, 1, 1, 0);
            type.preview = 1;
            var asset = ScriptableObject.CreateInstance<FogRegionProfile>();
            try
            {
                asset.Store(map);
                var saved = asset.Read();
                Check(saved.Valid() && saved.categories[0].Active.density == legacy.density &&
                    saved.categories[0].variants.Count == 2 && saved.categories[0].breakupRange == type.breakupRange &&
                    Mathf.Approximately(saved.categories[0].edgeDensity.Evaluate(.25f), .75f) &&
                    Mathf.Approximately(saved.categories[0].edgeCoverage.Evaluate(.25f), .84375f),
                    "Fog category settings or saved variant");
                area.vertices[1] = area.vertices[0];
                Check(!map.Valid() && saved.Valid(), "Invalid geometry or shared fog data");
            }
            finally { UnityEngine.Object.DestroyImmediate(asset); }
            CheckFogBorder();
            Debug.Log("多边形雾区、配置和边缘浓度与覆盖率验证通过");
        }

        private static void CheckFogBorder()
        {
            // Keep both side edges more than one fade width from the top-edge samples.
            var region = new FogRegion { size = .3f, horizontalStretch = 1.5f, speed = .5f };
            region.parts[0] = new Rect(-12, -5, 24, 10);
            var map = FogMap.Convert(region);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(FogSimulation.ShaderPath);
            using var world = new FogWorld(map, shader, null);
            const int width = 320, height = 140;
            var pixels = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
            var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var previous = RenderTexture.active;
            bool async = ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                Color32[] Sample(int view, float dt = 0)
                {
                    world.Step(null, dt, force: 1);
                    world.Composite(target, new Rect(-8, 1.5f, 16, 7), view, 0);
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    return pixels.GetPixels32();
                }

                var category = map.categories[0];
                var outline = Sample(3);
                var fog = Sample(1);
                category.breakupRange = new Vector2(.5f, .5f);
                var straight = Sample(3);
                category.breakupRange = new Vector2(0, .5f);
                var inner = Sample(3);
                category.breakupRange = new Vector2(.5f, 1);
                var outer = Sample(3);
                category.ResetEdge();
                category.edgeDensity = AnimationCurve.Linear(0, 1, 1, 0);
                var density = Sample(1);
                category.ResetEdge();
                category.edgeCoverage = AnimationCurve.Linear(0, 1, 1, 0);
                var coverage = Sample(1);
                category.ResetEdge();
                var restored = Sample(1);
                var moving = Sample(3, .25f);

                int core = 0, retreats = 0, extends = 0, changed = 0;
                int innerChanges = 0, outerChanges = 0, densityChanges = 0, coverageChanges = 0;
                for (int y = 0; y < height; y++)
                for (int x = 30; x < width - 30; x++)
                {
                    int i = y * width + x;
                    Check(fog[i].r == restored[i].r, "Reset changed the paused fog history");
                    if (y < 10)
                    {
                        Check(outline[i].r == 255 && fog[i].r == density[i].r && fog[i].r == coverage[i].r, "Fog core changed");
                        core += fog[i].r;
                    }
                    if (y >= 130) Check(outline[i].r == 0 && fog[i].r == 0, "Fog outside the band");
                    if (y < 12 || y >= 128) continue;
                    Check(Mathf.Abs(straight[i].r / 255f - (129.5f - y) / 120) < .01f, "Collapsed interval still warped");
                    if (y < 70)
                    {
                        Check(outer[i].r == straight[i].r, "Outer breakup leaked inside");
                        if (inner[i].r != straight[i].r) innerChanges++;
                    }
                    else
                    {
                        Check(inner[i].r == straight[i].r, "Inner breakup leaked outside");
                        if (outer[i].r != straight[i].r) outerChanges++;
                    }
                    if (y == 69 && outline[i].r < 128) retreats++;
                    if (y == 70 && outline[i].r > 128) extends++;
                    if (Mathf.Abs(moving[i].r - outline[i].r) > 5) changed++;
                    if (Mathf.Abs(density[i].r - fog[i].r) > 3) densityChanges++;
                    if (Mathf.Abs(coverage[i].r - fog[i].r) > 3) coverageChanges++;
                }
                Check(core > 0 && retreats > 0 && extends > 0 && changed > 0, "Static or uniform fog edge");
                Check(innerChanges > 0 && outerChanges > 0, "Inactive breakup interval");
                Check(densityChanges > 0 && coverageChanges > 0, "Inactive fog edge curve");
                Debug.Log($"雾区边缘取样 260 列，青线内收缩 {retreats} 列，向外延伸 {extends} 列，" +
                    $"单独调整浓度、覆盖率曲线分别改变 {densityChanges}、{coverageChanges} 个像素");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(pixels);
                ShaderUtil.allowAsyncCompilation = async;
            }
        }

        private static void CheckFixtureStructure()
        {
            // One post, a horizontal arm and a suspended housing with an open gap.
            const int width = 16, height = 24;
            var pixels = new Color32[width * height];
            for (int y = 2; y < height; y++)
            for (int x = 1; x <= 14; x++)
                if (x <= 3 || y <= 4 || (x == 10 && y <= 13) || (x >= 8 && y >= 10 && y <= 15))
                    pixels[y * width + x] = new Color32(255, 255, 255, 255);
            var image = new RoofSilhouette(width, height, pixels);
            var volume = new SpriteVolume(image, TidalResonance.VFX.LightShape.Fixture, .85f, .3f);
            // Root row 23 is at world Y=0.5. The emitter is in the opening,
            // where reading the surface texel directly would return zero.
            var bounds = new Bounds(new Vector3(8, 12, 0), new Vector3(16, 24, 0));
            Check(!image.Has(7 * width + 12) &&
                volume.TryFixtureHeight(bounds, 16.5f, 1, 0, out var foot, out var heightAtGap) &&
                Mathf.Approximately(foot, .5f) && Mathf.Approximately(heightAtGap, 16),
                "Fixture height in a transparent opening");
            Check(volume.TryFixtureHeight(bounds, 16.5f, .5f, 2, out var lifted, out var scaled) &&
                Mathf.Approximately(lifted, -1.5f) && Mathf.Approximately(scaled, 10),
                "Fixture scale or lift applied incorrectly");
            Check(!volume.TryFixtureHeight(bounds, 0, 1, 0, out _, out _), "Emitter below the foot needs fallback");
            Check(volume.Data[3 * width + 2].z == volume.Data[3 * width + 12].z, "Uneven lamp arm");
            Check(volume.Data[15 * width + 12].z > 0 && volume.Data[23 * width + 2].z == 0,
                "Fixture ground reference");
            Color cell = default;
            Vector2 owners = default;
            for (int row = 0; row < height; row++)
            {
                int i = row * width + 12;
                if (!image.Has(i)) continue;
                float z = volume.Data[i].z;
                SpriteVolume.AddFixtureSample(ref cell, ref owners, 7, z - .5f, z + .5f, 1);
            }
            Check(cell.g < 0 && cell.a > cell.b && -1 - cell.g > 0 && owners.x == 7 && owners.y == 7,
                "Fixture lost the gap between arm and housing");
            Check(cell.a > volume.FixtureFootBand && -1 - cell.g > volume.FixtureFootBand,
                "Suspended arm or housing classified as lamp support");
            Check(volume.Data[image.Last[2] * width + 2].z <= volume.FixtureFootBand,
                "Lamp post excluded from self shadows");
        }

        // Use the actual lamp and its animation frame. Keep the environment at midnight
        // while changing only the input to the lamp clock, so daylight cannot mask failure.
        [MenuItem("Tools/Tidal Resonance/验证高度场路灯")]
        private static void CheckStreetLights()
        {
            CheckFixtureStructure();
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath);
            Check(shader && shader.isSupported, "Height light shader unavailable");
            var previous = RenderTexture.active;
            bool async = ShaderUtil.allowAsyncCompilation;
            var target = RenderTexture.GetTemporary(129, 129, 0, RenderTextureFormat.ARGBHalf);
            var pixels = new Texture2D(129, 129, TextureFormat.RGBAFloat, false, true);
            int tested = 0;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                using var cmd = new CommandBuffer();
                foreach (var lamp in HeightPointLight.Active)
                {
                    if (!lamp || !lamp.FollowClock || lamp.Power(0) <= 0 || lamp.Power(12) > 0 ||
                        lamp.emission <= 0 || lamp.coreRadius <= 0) continue;
                    var fixture = lamp.includeFixture ? lamp.GetComponentInChildren<SpriteRenderer>() : null;
                    using var coverage = new MapCoverage
                    {
                        shader = shader,
                        hidden = go => go != lamp.gameObject && (!fixture || go != fixture.gameObject)
                    };
                    using var renderer = new HeightLightRenderer(new HeightLightSettings { cycling = true }, coverage);
                    renderer.SetHour(0);
                    float span = 2.4f * lamp.radius;
                    var rect = new Rect(lamp.Center - Vector2.one * (.5f * span), Vector2.one * span);
                    Color[] Sample(float hour)
                    {
                        renderer.clockHour = hour;
                        Check(renderer.Render(rect, 129, 129), "Lamp render unavailable");
                        cmd.Clear();
                        cmd.SetRenderTarget(target);
                        cmd.ClearRenderTarget(false, true, new Color(.2f, .2f, .2f));
                        renderer.Composite(cmd, target);
                        Graphics.ExecuteCommandBuffer(cmd);
                        RenderTexture.active = target;
                        pixels.ReadPixels(new Rect(0, 0, 129, 129), 0, 0);
                        return pixels.GetPixels();
                    }
                    var off = Sample(12);
                    var point = renderer.ResolvePoint(lamp);
                    if (lamp.heightMode == HeightPointLight.HeightMode.Manual || !fixture)
                        Check(!point.automatic && Mathf.Approximately(point.height, lamp.height), "Manual height changed");
                    else
                        Check(point.automatic && point.height > 0, "Automatic lamp height unavailable: " + lamp.name);
                    if (lamp.radius <= point.height) continue;
                    var on = Sample(0);
                    if (fixture) Check(renderer.tracked.Contains(fixture), "Lamp fixture missing from height field");
                    int center = 64 * 129 + 64;
                    Check((on[center] - off[center]).maxColorComponent > .02f, "No visible lamp core: " + lamp.name);
                    int lit = 0;
                    for (int i = 0; i < on.Length; i++)
                    {
                        int x = i % 129 - 64, y = i / 129 - 64;
                        if (x * x + y * y < 100) continue;
                        if ((on[i] - off[i]).maxColorComponent > .01f) lit++;
                    }
                    Check(lit > 32, "No light outside the lamp core: " + lamp.name);
                    tested++;
                }
                Check(tested > 0, "Open a scene with an enabled night lamp and a daytime off period");
                Check(!ShaderUtil.ShaderHasError(shader), "Point light shader failed");
                Debug.Log($"高度场路灯验证通过，共 {tested} 盏。");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(pixels);
                ShaderUtil.allowAsyncCompilation = async;
            }
        }

        private static void CheckFieldScale()
        {
            for (int quality = 0; quality <= 2; quality++)
            {
                // Same camera at night and sunrise. A longer shadow fits the
                // texture budget without throwing out every static caster.
                float Step(float w, float h, float previous = 0) =>
                    HeightLightRenderer.FieldStep(6.08f, new Rect(0, 0, w, h), quality, previous);
                float night = Step(8, 9);
                Check(Step(17, 9) == night && Step(9, 17) == night &&
                    Step(19, 14) == night && Step(14, 19) == night,
                    "Long shadows invalidated the static field");
                float budget = quality == 2 ? 640 : 960;
                Check(30 / Step(30, 4) <= 1.5f * budget + .01f &&
                    20 / Step(20, 20) <= budget + .01f, "Height field exceeded its texture budget");
                float large = Step(20, 20, night);
                Check(large > night && Step(19.9f, 19.9f, large) == large &&
                    Step(8, 9, large) == night, "Field scale oscillated or failed to recover");
            }
        }

        public static void Run()
        {
            CheckFieldScale();
            CheckFogMap();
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
            var map = FogMap.Convert(new FogRegion());
            map.areas.Add(new FogPolygon { vertices = new System.Collections.Generic.List<Vector2> {
                new Vector2(30,30), new Vector2(34,30), new Vector2(34,34), new Vector2(30,34) } });
            var region = map.categories[0];
            var polygon = map.areas[0];
            Check(polygon.Contains(Vector2.zero) && !polygon.Contains(Vector2.one * 20), "Fog boundary");
            float rising = region.Advance(0, true, 1);
            float falling = region.Advance(rising, false, 1);
            Check(rising > falling && falling > 0 && region.Advance(falling, true, 1) > falling, "Fog reversal");

            using var coverage = new MapCoverage { shader = light, cullingMask = 0 };
            using var sim = new FogWorld(map, fog, coverage);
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
                sim.Step(Vector2.zero, 1);
                Check(sim.Progress(0) > 0 && sim.Progress(1) == 0, "Independent fog entry");
                var previousFog = sim.Progress(0);
                sim.Step(new Vector2(32,32), .5f);
                Check(sim.Progress(0) < previousFog && sim.Progress(1) > 0, "Independent fog exit");
                sim.Step(Vector2.zero, .033f, force: 1);
                Check(sim.DensitySource(bounds) != null, sim.Error ?? "Fog unavailable");
                lighting.densitySource = sim.DensitySource;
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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using TidalResonance.VFX;
using UnityEditor;
using UnityEngine;
using Clock = System.Diagnostics.Stopwatch;

namespace TidalResonance.Editor
{
    internal static class RoofCacheBaker
    {
        private const string Folder = "Assets/Resources/RoofCache";

        [MenuItem("Tools/Tidal Resonance/烘焙当前地图屋顶")]
        private static void Bake() => Run(true);

        [MenuItem("Tools/Tidal Resonance/验证当前地图屋顶缓存")]
        private static void Check() => Run(false);

        private static void Run(bool bake)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("请在编辑模式下检查屋顶");
            var camera = Camera.main;
            var component = camera ? camera.GetComponent<HeightLightCamera>() : null;
            var profile = component ? component.LightingProfile : null;
            var settings = profile ? JsonUtility.FromJson<HeightLightSettings>(JsonUtility.ToJson(profile.settings))
                : new HeightLightSettings();
            var feature = AssetDatabase.LoadAllAssetsAtPath("Assets/Settings/Renderer2D.asset")
                .OfType<HeightLightFeature>().FirstOrDefault();
            bool async = ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                using var coverage = new MapCoverage
                {
                    shader = AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath),
                    cullingMask = camera ? camera.cullingMask : -1
                };
                using var source = new HeightLightRenderer(settings, coverage)
                    { buildingSprites = feature ? feature.BuildingSprites : null };
                var unique = new Dictionary<string, SpriteVolume>();
                foreach (var volume in source.ScanUncachedRoofs())
                    unique.TryAdd(RoofCache.Key(volume.Image, settings.thickness, settings.ridge), volume);
                if (unique.Count == 0) throw new InvalidOperationException("当前地图没有可烘焙的屋顶");
                if (bake) Save(unique);
                Verify(unique, settings, bake);
                using var cached = new HeightLightRenderer(settings, coverage) { buildingSprites = source.buildingSprites };
                if (!cached.Render(new Rect(0, 0, 1, 1), 64, 64) || source.ProxyCount != cached.ProxyCount)
                    throw new InvalidOperationException("检查缓存后投影对象数量不一致");
                if (cached.RoofCacheHits < unique.Count) throw new InvalidDataException("运行时扫描未命中所有屋顶");
                Debug.Log($"[RoofCache] 同一地图扫描 {source.scanMs:F1} ms → {cached.scanMs:F1} ms，共 {cached.ProxyCount} 个投影对象，屋顶命中 {cached.RoofCacheHits}");
            }
            finally { ShaderUtil.allowAsyncCompilation = async; }
        }

        private static void Save(Dictionary<string, SpriteVolume> roofs)
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/Resources", "RoofCache");
            int written = 0;
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var item in roofs)
                {
                    Store(item.Key, item.Value, false);
                    Store(item.Key, item.Value, true);
                }
            }
            finally { AssetDatabase.StopAssetEditing(); }
            Debug.Log($"[RoofCache] 已写入 {written} 个文件");

            void Store(string key, SpriteVolume volume, bool surface)
            {
                string path = $"{Folder}/{key}{(surface ? RoofCache.Surface : "")}.bytes";
                var data = RoofCache.Encode(key, volume, surface);
                if (File.Exists(path) && data.AsSpan().SequenceEqual(File.ReadAllBytes(path))) return;
                File.WriteAllBytes(path, data);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                written++;
            }
        }

        private static bool Same<T>(T[] a, T[] b) where T : unmanaged =>
            (a == null) == (b == null) && MemoryMarshal.AsBytes(a.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b.AsSpan()));

        private static void Verify(Dictionary<string, SpriteVolume> roofs, HeightLightSettings settings, bool bakedNow)
        {
            var timer = new Clock();
            double geometry = 0, surfaces = 0, generated = 0;
            foreach (var item in roofs)
            {
                var original = item.Value;
                var image = original.Image;
                if (RoofCache.Key(image, settings.thickness + .01f, settings.ridge) == item.Key ||
                    RoofCache.Key(image, settings.thickness, settings.ridge + .01f) == item.Key)
                    throw new InvalidDataException("屋顶缓存没有区分参数");
                timer.Restart();
                var loaded = RoofCache.TryLoad(image, settings.thickness, settings.ridge);
                geometry += timer.Elapsed.TotalMilliseconds;
                if (loaded == null || loaded.Root != original.Root || loaded.Peak != original.Peak ||
                    loaded.MinDepth != original.MinDepth || loaded.MaxDepth != original.MaxDepth ||
                    !Same(loaded.Data, original.Data) || !Same(loaded.ContactRows, original.ContactRows) ||
                    !Same(loaded.RoofEdges, original.RoofEdges) || !Same(loaded.CasterLimits, original.CasterLimits) ||
                    !Same(loaded.Transverse, original.Transverse))
                    throw new InvalidDataException($"屋顶遮挡缓存缺失或不匹配 {item.Key}");
                timer.Restart();
                var bytes = RoofCache.LoadSurface(loaded);
                if (bytes == null) throw new InvalidDataException($"缺少屋顶表面 {item.Key}");
                var result = RoofCache.DecodeSurface(loaded, bytes, true);
                surfaces += timer.Elapsed.TotalMilliseconds;
                timer.Restart();
                var expected = HeightLightRenderer.SurfacePixels(original);
                generated += timer.Elapsed.TotalMilliseconds;
                if (!Same(result.pixels, expected.pixels) || !Same(result.vectors, expected.vectors))
                    throw new InvalidDataException($"屋顶表面不匹配 {item.Key}");
            }
            // Baking already populated the slope array. Time fresh generation only in the independent check.
            Debug.Log($"[RoofCache] {roofs.Count} 份屋顶逐项一致，体积载入 {geometry:F1} ms，表面载入 {surfaces:F1} ms" +
                (bakedNow ? "" : $"，表面生成 {generated:F1} ms"));
        }
    }
}

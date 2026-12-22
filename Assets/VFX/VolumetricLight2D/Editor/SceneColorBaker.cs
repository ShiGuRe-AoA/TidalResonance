using System;
using System.IO;
using TidalResonance.VFX;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static TidalResonance.VFX.HeightLightSettings;

namespace TidalResonance.Editor
{
    // Artists edit linear RGB. Convert only at import so temporal blending stays perceptual.
    internal sealed class SceneColorImporter : AssetPostprocessor
    {
        private bool IsLut => assetPath.Contains("/SceneColorLUT/LUT_") && assetPath.EndsWith(".exr", StringComparison.OrdinalIgnoreCase);

        // Avoid a global OnPreprocessTexture dependency on every sprite in the project.
        internal static void Configure(string path)
        {
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            if (!importer) throw new InvalidDataException($"无法导入色体 {path}");
            var options = new TextureImporterSettings();
            importer.ReadTextureSettings(options);
            options.textureType = TextureImporterType.Default;
            options.textureShape = TextureImporterShape.Texture3D;
            options.flipbookRows = options.flipbookColumns = 8;
            options.sRGBTexture = false;
            options.mipmapEnabled = false;
            options.readable = false;
            options.wrapMode = TextureWrapMode.Clamp;
            options.filterMode = FilterMode.Bilinear;
            importer.SetTextureSettings(options);
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            var platform = importer.GetDefaultPlatformTextureSettings();
            platform.format = TextureImporterFormat.RGBAHalf;
            importer.SetPlatformTextureSettings(platform);
            importer.SaveAndReimport();
        }

        private void OnPostprocessTexture3D(Texture3D texture)
        {
            if (!IsLut) return;
            if (texture.width != 64 || texture.height != 64 || texture.depth != 64)
                throw new InvalidDataException($"色体必须是 512×512 的 8×8 切片图 {assetPath}");
            var pixels = texture.GetPixels();
            for (int i = 0; i < pixels.Length; i++)
            {
                Vector3 lab = LightRamp.LinearToLab(pixels[i]);
                pixels[i] = new Color(lab.x, lab.y, lab.z, 1);
            }
            texture.SetPixels(pixels);
            texture.Apply(false);
        }
    }

    internal static class SceneColorBaker
    {
        internal const string DefaultFolder = "Assets/Resources/SceneColorLUT";
        private const int Size = SceneColorVolume.Size;

        [MenuItem("Tools/Tidal Resonance/补齐默认昼夜色体")]
        private static void GenerateDefaults()
        {
            using var generator = new SceneColorVolume();
            var keys = (DayKey[])DefaultDayKeys.Clone();
            for (int i = 0; i < keys.Length; i++)
            {
                string path = PathFor(DefaultFolder, keys[i]);
                if (!File.Exists(path)) Write(generator, keys, i, path);
                else if (!AssetDatabase.LoadAssetAtPath<Texture3D>(path)) SceneColorImporter.Configure(path);
                Load(path);
            }
            Debug.Log($"已检查 {keys.Length} 张默认昼夜色体");
        }

        private static string PathFor(string folder, DayKey key) =>
            $"{folder}/{SceneColorVolume.FileName(key.hour)}.exr";

        private static Texture3D Load(string path)
        {
            var volume = AssetDatabase.LoadAssetAtPath<Texture3D>(path);
            if (!volume || volume.width != Size || volume.height != Size || volume.depth != Size ||
                volume.format != TextureFormat.RGBAHalf || volume.mipmapCount != 1)
                throw new InvalidDataException($"请检查色体导入设置或补齐默认昼夜色体 {path}");
            return volume;
        }

        internal static Texture3D[] Bake(string path, HeightLightSettings settings, HeightLightProfile previous)
        {
            var keys = (DayKey[])settings.dayKeys.Clone();
            var result = new Texture3D[keys.Length];
            string folder = path.Substring(0, path.LastIndexOf('.')) + "/SceneColorLUT";
            using var generator = new SceneColorVolume();
            for (int i = 0; i < keys.Length; ++i)
            {
                if (previous && previous.volumes != null && i < previous.volumes.Length && previous.volumes[i] &&
                    i < previous.settings.dayKeys.Length && SceneColorVolume.SameMapping(keys[i], previous.settings.dayKeys[i]))
                {
                    result[i] = previous.volumes[i];
                    continue;
                }
                if (SceneColorVolume.SameMapping(keys[i], DefaultDayKeys[i]))
                {
                    result[i] = Load(PathFor(DefaultFolder, keys[i]));
                    continue;
                }
                string file = PathFor(folder, keys[i]);
                // Keep older files usable by duplicated profiles and by Undo.
                if (File.Exists(file)) file = AssetDatabase.GenerateUniqueAssetPath(file);
                Write(generator, keys, i, file);
                result[i] = Load(file);
            }
            return result;
        }

        internal static Color[] Read(Texture volume)
        {
            var request = AsyncGPUReadback.Request(volume, 0, TextureFormat.RGBAFloat);
            request.WaitForCompletion();
            if (request.hasError) throw new InvalidOperationException("无法读取色体");
            var data = new Color[Size * Size * Size];
            int n = request.GetData<Color>().Length;
            if (request.layerCount * n != data.Length) throw new InvalidDataException("色体切片数量异常");
            for (int i = 0; i < request.layerCount; i++)
                Unity.Collections.NativeArray<Color>.Copy(request.GetData<Color>(i), 0, data, i * n, n);
            return data;
        }

        private static void Write(SceneColorVolume generator, DayKey[] keys, int index, string path)
        {
            var rt = generator.Preview(keys, index);
            if (!rt) throw new InvalidOperationException("当前设备无法烘焙色体");
            var data = Read(rt);
            var atlas = new Texture2D(8 * Size, 8 * Size, TextureFormat.RGBAHalf, false, true);
            try
            {
                var pixels = new Color[Size * Size * Size];
                for (int z = 0; z < Size; z++)
                for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    Color lab = data[(z * Size + y) * Size + x];
                    int column = (z % 8) * Size + x;
                    int row = (7 - z / 8) * Size + y;
                    pixels[row * 8 * Size + column] = LightRamp.ToLinear(new Vector3(lab.r, lab.g, lab.b));
                }
                atlas.SetPixels(pixels);
                atlas.Apply(false);
                byte[] bytes = atlas.EncodeToEXR(Texture2D.EXRFlags.CompressZIP);
                EnsureFolder(path.Substring(0, path.LastIndexOf('/')));
                File.WriteAllBytes(path, bytes);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                SceneColorImporter.Configure(path);
            }
            finally { UnityEngine.Object.DestroyImmediate(atlas); }
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            int slash = folder.LastIndexOf('/');
            string parent = folder.Substring(0, slash);
            EnsureFolder(parent);
            if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, folder.Substring(slash + 1))))
                throw new IOException($"无法创建色体目录 {folder}");
        }
    }
}

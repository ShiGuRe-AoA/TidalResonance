using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using UnityEngine;

namespace TidalResonance.VFX
{
    // Version both streams together when RoofTrace, surface packing or the binary layout changes.
    internal static class RoofCache
    {
        private const int Version = 1;
        private const string Folder = "RoofCache/";
        internal const string Surface = "_surface";

        internal static string Key(RoofSilhouette image, float thickness, float ridge)
        {
            var hash = Hash128.Compute(image.Pixels);
            hash.Append(Version);
            hash.Append(image.W);
            hash.Append(image.H);
            hash.Append(thickness);
            hash.Append(ridge);
            return hash.ToString();
        }

        private static byte[] Load(string key)
        {
            var asset = Resources.Load<TextAsset>(Folder + key);
            if (!asset) return null;
            // Only this cache consumes these assets. Workers keep the managed copy.
            var data = asset.bytes;
            Resources.UnloadAsset(asset);
            return data;
        }

        internal static byte[] LoadSurface(SpriteVolume volume) =>
            volume.cacheKey == null ? null : Load(volume.cacheKey + Surface);

        private static T[] Read<T>(Stream stream, int count) where T : unmanaged
        {
            var values = new T[count];
            var bytes = MemoryMarshal.AsBytes(values.AsSpan());
            while (!bytes.IsEmpty)
            {
                int n = stream.Read(bytes);
                if (n <= 0) throw new EndOfStreamException();
                bytes = bytes.Slice(n);
            }
            return values;
        }

        private static GZipStream Open(byte[] bytes, string key)
        {
            var input = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
            try
            {
                if (input.ReadByte() != key.Length || System.Text.Encoding.ASCII.GetString(Read<byte>(input, key.Length)) != key)
                    throw new InvalidDataException("屋顶缓存标识不匹配");
                return input;
            }
            catch
            {
                input.Dispose();
                throw;
            }
        }

        internal static SpriteVolume TryLoad(RoofSilhouette image, float thickness, float ridge)
        {
            string key = Key(image, thickness, ridge);
            byte[] bytes = Load(key);
            if (bytes == null) return null;
            try
            {
                using var input = Open(bytes, key);
                using var reader = new BinaryReader(input);
                int root = reader.ReadInt32();
                int n = image.Pixels.Length;
                var samples = Read<SpriteVolume.Sample>(input, n);
                var contacts = Read<int>(input, image.W);
                var edges = Read<byte>(input, n);
                var transverse = reader.ReadBoolean() ? Read<bool>(input, n) : null;
                var limits = reader.ReadBoolean() ? Read<RoofTrace.CasterLimit>(input, image.W) : null;
                if (input.ReadByte() >= 0) throw new InvalidDataException();
                return new SpriteVolume(image, key, root, samples, contacts, edges, transverse, limits);
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException)
            {
                Debug.LogWarning($"屋顶缓存 {key} 不可用，已重新计算。{e.Message}");
                return null;
            }
        }

        internal static (Color[] pixels, Color[] vectors) DecodeSurface(SpriteVolume volume, byte[] bytes, bool verify = false)
        {
            if (bytes != null)
            {
                try
                {
                    using var input = Open(bytes, volume.cacheKey + Surface);
                    // The caster already holds z, front and the three normal channels.
                    // Only the surface class/luminance and the two relief slopes are unique.
                    int n = volume.Data.Length;
                    var detail = Read<Vector3>(input, n);
                    if (input.ReadByte() >= 0) throw new InvalidDataException();
                    var pixels = new Color[n];
                    var vectors = new Color[n];
                    for (int i = 0; i < n; ++i)
                    {
                        if (!volume.Image.Has(i)) continue;
                        ref readonly var s = ref volume.Data[i];
                        pixels[i] = new Color(s.z, s.front, detail[i].x, detail[i].y);
                        vectors[i] = new Color(s.normal.x, s.normal.y, s.normal.z, detail[i].z);
                    }
                    return (pixels, vectors);
                }
                catch (Exception e) when (!verify && (e is IOException || e is InvalidDataException))
                {
                    Debug.LogWarning($"屋顶表面缓存 {volume.cacheKey} 不可用，已重新计算。{e.Message}");
                }
            }
            return HeightLightRenderer.SurfacePixels(volume);
        }

#if UNITY_EDITOR
        internal static byte[] Encode(string key, SpriteVolume volume, bool surface)
        {
            using var output = new MemoryStream();
            using (var zip = new GZipStream(output, System.IO.Compression.CompressionLevel.Optimal, true))
            using (var writer = new BinaryWriter(zip))
            {
                void Write<T>(T[] values) where T : unmanaged => zip.Write(MemoryMarshal.AsBytes(values.AsSpan()));
                var header = System.Text.Encoding.ASCII.GetBytes(surface ? key + Surface : key);
                writer.Write((byte)header.Length);
                writer.Write(header);
                if (surface)
                {
                    var pair = HeightLightRenderer.SurfacePixels(volume);
                    var detail = new Vector3[volume.Data.Length];
                    for (int i = 0; i < detail.Length; ++i)
                        detail[i] = new Vector3(pair.pixels[i].b, pair.pixels[i].a, pair.vectors[i].a);
                    Write(detail);
                }
                else
                {
                    writer.Write(volume.Root);
                    Write(volume.Data);
                    Write(volume.ContactRows);
                    Write(volume.RoofEdges);
                    writer.Write(volume.Transverse != null);
                    if (volume.Transverse != null) Write(volume.Transverse);
                    writer.Write(volume.CasterLimits != null);
                    if (volume.CasterLimits != null) Write(volume.CasterLimits);
                }
            }
            return output.ToArray();
        }
#endif
    }
}

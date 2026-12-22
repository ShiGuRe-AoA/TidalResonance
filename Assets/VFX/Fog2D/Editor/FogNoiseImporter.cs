using System;
using System.IO;
using TidalResonance.VFX;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Rendering;

namespace TidalResonance.Editor
{
    [ScriptedImporter(1, "fognoise")]
    internal sealed class FogNoiseImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            uint seed = uint.Parse(File.ReadAllText(ctx.assetPath).Trim());
            var texture = Path.GetFileNameWithoutExtension(ctx.assetPath) switch
            {
                "Mist" => FogFlow.CreateMist(seed),
                "Flow" => FogFlow.Create(seed),
                _ => throw new InvalidDataException("雾效纹理应命名为 Mist 或 Flow")
            };
            ctx.AddObjectToAsset("noise", texture);
            ctx.SetMainObject(texture);
        }

        [MenuItem("Tools/Tidal Resonance/验证雾气烘焙纹理")]
        private static void Check()
        {
            Compare("Flow", FogFlow.Create(137));
            Compare("Mist", FogFlow.CreateMist(127));
            Debug.Log("[FogNoise] 雾气流场和噪声全部 mip 层与原算法逐字节一致");
        }

        private static void Compare(string name, Texture2D expected)
        {
            try
            {
                var stored = Resources.Load<Texture2D>("FogNoise/" + name);
                if (!stored || stored.width != expected.width || stored.height != expected.height ||
                    stored.graphicsFormat != expected.graphicsFormat || stored.mipmapCount != expected.mipmapCount ||
                    stored.wrapMode != expected.wrapMode || stored.filterMode != expected.filterMode || stored.isReadable)
                    throw new InvalidDataException($"雾气纹理设置错误 {name}");
                for (int i = 0; i < stored.mipmapCount; i++)
                {
                    var a = AsyncGPUReadback.Request(stored, i);
                    var b = AsyncGPUReadback.Request(expected, i);
                    a.WaitForCompletion();
                    b.WaitForCompletion();
                    if (a.hasError || b.hasError || !a.GetData<byte>().ToArray().AsSpan().SequenceEqual(b.GetData<byte>().ToArray()))
                        throw new InvalidDataException($"雾气纹理不匹配 {name} mip {i}");
                }
            }
            finally { DestroyImmediate(expected); }
        }
    }
}

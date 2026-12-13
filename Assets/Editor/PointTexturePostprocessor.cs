using System;
using UnityEditor;
using UnityEngine;

namespace TidalResonance.Editor
{
    internal sealed class PointTexturePostprocessor : AssetPostprocessor
    {
        private void OnPreprocessTexture()
        {
            if (!assetPath.StartsWith("Assets/", StringComparison.Ordinal) ||
                !assetImporter.importSettingsMissing)
            {
                return;
            }

            ((TextureImporter)assetImporter).filterMode = FilterMode.Point;
        }
    }
}

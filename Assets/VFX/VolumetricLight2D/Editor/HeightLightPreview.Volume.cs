using System;
using System.Collections.Generic;
using TidalResonance.VFX;
using UnityEditor;
using UnityEngine;
using static TidalResonance.VFX.HeightLightSettings;

namespace TidalResonance.Editor
{
    internal sealed partial class HeightLightPreview
    {
        private bool showVolume;
        private int sampleKey = -1;

        private void DrawVolume()
        {
            showVolume = EditorGUILayout.Foldout(showVolume, "三维色体 · 原色与目标色", true);
            if (!showVolume) return;
            if (!SceneColorVolume.Supported)
                EditorGUILayout.HelpBox("当前图形设备或色彩空间不支持色体，预览使用环境色乘算。", MessageType.Warning);
            settings.colorVolumeStrength = EditorGUILayout.Slider("全局强度", settings.colorVolumeStrength, 0, 1);
            int index = EditableKey();
            int pick = EditorGUILayout.Popup("编辑时刻", index + 1, AtmosphereTimes) - 1;
            if (pick != index)
            {
                index = pick;
                if (index >= 0) Seek(settings.dayKeys[index].hour);
                else
                {
                    playing = true;
                    lastTick = EditorApplication.timeSinceStartup;
                }
            }
            if (index < 0)
            {
                EditorGUILayout.HelpBox("选择时刻编辑颜色配对。播放时在相邻色体之间连续过渡。", MessageType.Info);
                return;
            }

            ref DayKey key = ref settings.dayKeys[index];
            if (key.matches == null || key.matches.Length == 0) key.matches = SceneColorVolume.Defaults(key);
            EditorGUILayout.LabelField("原色 → 目标色（曝光前）    影响半径为 OKLab 距离", EditorStyles.miniLabel);
            int remove = -1;
            for (int i = 0; i < key.matches.Length; ++i)
            {
                ref ColorMatch pair = ref key.matches[i];
                EditorGUILayout.BeginHorizontal();
                pair.source = Swatch(pair.source);
                GUILayout.Label("→", GUILayout.Width(16));
                if (pair.automatic) pair.target = SceneColorVolume.Suggest(pair.source, key);
                EditorGUI.BeginChangeCheck();
                pair.target = Swatch(pair.target);
                if (EditorGUI.EndChangeCheck()) pair.automatic = false;
                pair.automatic = GUILayout.Toggle(pair.automatic, "自动", GUILayout.Width(48));
                pair.radius = EditorGUILayout.Slider(pair.radius, .025f, .6f);
                using (new EditorGUI.DisabledScope(key.matches.Length == 1))
                    if (GUILayout.Button("−", GUILayout.Width(22))) remove = i;
                EditorGUILayout.EndHorizontal();
            }
            if (remove >= 0)
            {
                var keep = new List<ColorMatch>(key.matches);
                keep.RemoveAt(remove);
                key.matches = keep.ToArray();
            }

            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(key.matches.Length >= SceneColorVolume.Limit))
            {
                if (GUILayout.Button("添加配对"))
                {
                    Array.Resize(ref key.matches, key.matches.Length + 1);
                    key.matches[key.matches.Length - 1] = SceneColorVolume.Match(Color.gray, key);
                }
                using (new EditorGUI.DisabledScope(!enabledPreview || lighting.view != 0 || !SceneView.lastActiveSceneView))
                {
                    if (GUILayout.Button("从当前画面补充原色"))
                    {
                        sampleKey = index;
                        SceneView.RepaintAll();
                    }
                }
            }
            if (GUILayout.Button("还原此时刻")) key.matches = SceneColorVolume.Defaults(key);
            EditorGUILayout.EndHorizontal();
        }

        private static Color Swatch(Color color) =>
            EditorGUILayout.ColorField(GUIContent.none, color, true, false, false, GUILayout.Width(54));

        // One explicit readback of the unlit view, before fog or the current grade.
        private void SampleVolume(RenderTexture scene)
        {
            int index = sampleKey;
            sampleKey = -1;
            if (index != EditableKey()) return;
            var old = RenderTexture.active;
            var sample = RenderTexture.GetTemporary(128, 72, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var read = new Texture2D(128, 72, TextureFormat.RGBA32, false);
            try
            {
                Graphics.Blit(scene, sample);
                RenderTexture.active = sample;
                read.ReadPixels(new Rect(0, 0, 128, 72), 0, 0);
                int added = AppendColors(ref settings.dayKeys[index], read.GetPixels32());
                ShowNotification(new GUIContent($"补充了 {added} 种原色"));
                Repaint();
            }
            finally
            {
                RenderTexture.active = old;
                RenderTexture.ReleaseTemporary(sample);
                DestroyImmediate(read);
            }
        }

        internal static int AppendColors(ref DayKey key, Color32[] pixels)
        {
            var bins = new Dictionary<int, (int count, Color32 color)>();
            foreach (var c in pixels)
            {
                if (c.a < 240) continue;
                int bin = (c.r >> 4) * 256 + (c.g >> 4) * 16 + (c.b >> 4);
                bins.TryGetValue(bin, out var old);
                bins[bin] = (old.count + 1, c);
            }
            var ranked = new List<(int count, Color32 color)>(bins.Values);
            ranked.Sort((a,b) => b.count.CompareTo(a.count));
            var matches = new List<ColorMatch>(key.matches);
            foreach (var item in ranked)
            {
                if (matches.Count >= SceneColorVolume.Limit || item.count < 3) break;
                Vector3 lab = LightRamp.ToLab(item.color);
                if (matches.Exists(p => (LightRamp.ToLab(p.source) - lab).sqrMagnitude < .01f)) continue;
                matches.Add(SceneColorVolume.Match(item.color, key));
            }
            int added = matches.Count - key.matches.Length;
            key.matches = matches.ToArray();
            return added;
        }
    }
}

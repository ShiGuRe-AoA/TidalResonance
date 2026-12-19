using TidalResonance.VFX;
using static TidalResonance.VFX.HeightLightSettings;
using static TidalResonance.VFX.HeightLightRenderer;
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TidalResonance.Editor
{
    internal sealed partial class HeightLightPreview
    {
        private static readonly string[] WeatherNames = { "晴天", "阴天" };

        [SerializeField] private string weatherKey;
        private int selectedZone;
        private bool zonesOpen = true, editZone;
        private void CheckWeatherScene(bool reload = false)
        {
            var scene = SceneManager.GetActiveScene();
            string key = "Tidal.Weather.v1/" + Application.dataPath + "/" +
                (string.IsNullOrEmpty(scene.path) ? "session-" + scene.handle : scene.path);
            if (!reload && weatherKey == key)
            {
                EnsureEdgeSettings();
                return;
            }
            weatherKey = key;
            settings.weather = EditorPrefs.HasKey(key) ? JsonUtility.FromJson<WeatherLayout>(EditorPrefs.GetString(key))
                                              : new WeatherLayout();
            EnsureEdgeSettings();
            selectedZone = 0;
            editZone = false;
            lighting.weatherDirty = true;
            if (lighting.view == 8 && !settings.weather.enabled) lighting.view = 0;
            Repaint();
        }

        // Older saved layouts and open windows predate the two edge fields.
        private void EnsureEdgeSettings()
        {
            // Layouts saved before distance-based penumbrae only store the far softness.
            if (settings.weather.softDistance <= 0) settings.weather.softDistance = DefaultSoftDistance;
            if (settings.weather.hasEdgeSettings) return;
            var defaults = new Zone();
            foreach (var z in settings.weather.zones)
            {
                z.roundness = defaults.roundness;
                z.irregularity = defaults.irregularity;
            }
            settings.weather.hasEdgeSettings = true;
            lighting.weatherDirty = true;
        }

        private void AddWeatherZone(bool half)
        {
            var cam = SceneView.lastActiveSceneView.camera;
            Rect bounds = VisibleBounds(cam);
            float h = bounds.height, w = bounds.width;
            settings.weather.zones.Add(new Zone
            {
                name = "区域 " + (settings.weather.zones.Count + 1),
                center = bounds.center + (half ? Vector2.right * w * .31f : Vector2.zero),
                size = half ? new Vector2(.62f * w, h * 1.3f) : new Vector2(w * .45f, h * .55f),
                fade = Mathf.Min(w, h) * .12f,
                weather = 1 - settings.weather.background
            });
            selectedZone = settings.weather.zones.Count - 1;
            editZone = true;
            lighting.weatherDirty = true;
            SceneView.RepaintAll();
        }

        private void DrawWeatherControls()
        {
            EditorGUILayout.BeginHorizontal();
            settings.weather.enabled = EditorGUILayout.ToggleLeft("区域天气", settings.weather.enabled, EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(SceneManager.GetActiveScene().path)))
            {
                if (GUILayout.Button("保存到本机", GUILayout.Width(88)))
                    EditorPrefs.SetString(weatherKey, JsonUtility.ToJson(settings.weather));
                if (GUILayout.Button("重新读取", GUILayout.Width(74)))
                {
                    CheckWeatherScene(true);
                    SceneView.RepaintAll();
                }
            }
            EditorGUILayout.EndHorizontal();
            if (!settings.weather.enabled)
            {
                if (lighting.view == 8) lighting.view = 0;
                EditorGUILayout.HelpBox("启用后可划定天气区域并调整昼夜差异。阴天光照在「调色」页设置。", MessageType.Info);
                return;
            }

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("昼夜天气差异", EditorStyles.boldLabel);
            DrawWeatherDifference();
            EditorGUILayout.EndVertical();

            zonesOpen = EditorGUILayout.Foldout(zonesOpen, $"天气区域（{settings.weather.zones.Count}）", true);
            if (zonesOpen)
            {
                EditorGUI.BeginChangeCheck();
                settings.weather.background = EditorGUILayout.Popup("区域外天气", settings.weather.background, WeatherNames);
                using (new EditorGUI.DisabledScope(!SceneView.lastActiveSceneView || !SceneView.lastActiveSceneView.in2DMode))
                {
                    EditorGUILayout.BeginHorizontal();
                    if (GUILayout.Button("新增矩形")) AddWeatherZone(false);
                    if (GUILayout.Button("右半屏放置对照区")) AddWeatherZone(true);
                    EditorGUILayout.EndHorizontal();
                }
                if (settings.weather.zones.Count > 0) DrawZoneSettings();
                else EditorGUILayout.HelpBox("添加对照区可直接比较晴天与阴天。放置后区域固定在地图上。", MessageType.Info);
                if (EditorGUI.EndChangeCheck()) lighting.weatherDirty = true;
            }
        }

        private void DrawZoneSettings()
        {
            var zones = settings.weather.zones;
            var labels = new string[zones.Count];
            for (int i = 0; i < zones.Count; i++)
                labels[i] = $"{i+1}. {zones[i].name} · {WeatherNames[zones[i].weather]}" + (zones[i].enabled ? "" : "（停用）");
            selectedZone = EditorGUILayout.Popup("当前区域", Mathf.Clamp(selectedZone, 0, zones.Count-1), labels);
            var z = zones[selectedZone];
            EditorGUILayout.BeginHorizontal();
            z.enabled = EditorGUILayout.ToggleLeft("启用", z.enabled, GUILayout.Width(56));
            z.name = EditorGUILayout.TextField(z.name);
            z.weather = EditorGUILayout.Popup(z.weather, WeatherNames, GUILayout.Width(74));
            EditorGUILayout.EndHorizontal();
            z.center = EditorGUILayout.Vector2Field("中心坐标", z.center);
            z.size = Vector2.Max(Vector2.one * .01f, EditorGUILayout.Vector2Field("宽度与高度", z.size));
            z.fade = Mathf.Max(0, EditorGUILayout.FloatField("边缘内侧过渡宽度", z.fade));
            if (z.fade > FadeWidth(z))
                EditorGUILayout.LabelField($"过渡宽度已限制为短边的一半（{FadeWidth(z):0.###}）", EditorStyles.miniLabel);
            z.roundness = EditorGUILayout.Slider("边界圆润度 (%)", z.roundness * 100, 0, 100) * .01f;
            z.irregularity = EditorGUILayout.Slider("边界不规则度 (%)", z.irregularity * 100, 0, 100) * .01f;
            if (z.irregularity > .35f)
                EditorGUILayout.LabelField("云瓣向内延伸，过渡宽度控制边缘柔和度。内框为满强度保留区。", EditorStyles.wordWrappedMiniLabel);
            z.priority = EditorGUILayout.IntField("优先级（大值在上）", z.priority);
            EditorGUILayout.BeginHorizontal();
            editZone = GUILayout.Toggle(editZone, "在场景中拖动中心和角点");
            if (GUILayout.Button("移除区域", GUILayout.Width(84)))
            {
                zones.RemoveAt(selectedZone);
                selectedZone = Mathf.Max(0, selectedZone - 1);
                lighting.weatherDirty = true;
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawOvercastSettings()
        {
            EditorGUILayout.LabelField("投影与补光", EditorStyles.boldLabel);
            DrawShadowSoftness(ref settings.weather.contactSoftness, ref settings.weather.softness, ref settings.weather.softDistance);
            settings.weather.ambient = EditorGUILayout.Slider("环境亮度", settings.weather.ambient, 0, 1);
            settings.weather.fill = EditorGUILayout.Slider("天空补光", settings.weather.fill, 0, 1);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("直射、散射与环境色", EditorStyles.boldLabel);
            int index = EditableKey();
            if (settings.cycling)
            {
                int pick = EditorGUILayout.Popup("阴天时刻", index + 1, AtmosphereTimes) - 1;
                if (pick != index)
                {
                    if (pick >= 0) Seek(settings.dayKeys[pick].hour);
                    else
                    {
                        playing = true;
                        lastTick = EditorApplication.timeSinceStartup;
                    }
                    index = pick;
                }
                if (index < 0) EditorGUILayout.LabelField("选择时刻可暂停并调整对应节点。", EditorStyles.miniLabel);
            }
            if (!settings.cycling || index >= 0)
            {
                CloudKey k = settings.cycling ? settings.weather.keys[index] : settings.weather.manual;
                k.direct = EditorGUILayout.Slider("直射倍率", k.direct, 0, 1);
                k.contrast = EditorGUILayout.Slider("光照对比度", k.contrast, 0, 1);
                k.density = EditorGUILayout.Slider("散射浓度", k.density, 0, 1);
                Color tint = EditorGUILayout.ColorField(EnvironmentLabel, k.tint, false, false, false);
                tint.a = EditorGUILayout.Slider("环境色强度", k.tint.a, 0, 1);
                k.tint = tint;
            }
            settings.weather.scatter = EditorGUILayout.ColorField(new GUIContent("散射光色"), settings.weather.scatter, false, false, false);
            EditorGUILayout.EndVertical();
        }

        private void DrawWeatherHandles(SceneView scene)
        {
            if (!enabledPreview || !scene.in2DMode || !settings.weather.enabled || panel != Panel.Weather || !zonesOpen || !editZone ||
                selectedZone >= settings.weather.zones.Count || (lighting.view != 0 && lighting.view != 8)) return;
            var z = settings.weather.zones[selectedZone];
            if (!z.enabled) return;
            Vector2 Drag(Vector2 p, Handles.CapFunction cap) => Handles.Slider2D(p, Vector3.forward,
                Vector3.right, Vector3.up, HandleUtility.GetHandleSize(p) * .085f, cap, Vector2.zero);
            using (new Handles.DrawingScope(z.weather == 1 ? Color.cyan : Color.yellow))
            {
                Rect rect = new Rect(z.center - z.size * .5f, z.size);
                float radius = CornerRadius(z);
                if (radius > 0) Handles.DrawSolidRectangleWithOutline(rect, Color.clear, Handles.color * .25f);
                DrawWeatherOutline(rect, radius, Handles.color);
                // Same guaranteed full-weight depth as the WeatherWeight pass.
                float span = Mathf.Min(z.size.x, z.size.y);
                float fade = FadeWidth(z);
                float cloud = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.35f, 1, z.irregularity));
                float inset = Mathf.Lerp(fade, .32f * span + .5f * Mathf.Min(.14f * span, fade * .46f), cloud);
                if (inset > 0)
                    DrawWeatherOutline(new Rect(rect.min + Vector2.one * inset, rect.size - Vector2.one * (2 * inset)),
                        Mathf.Max(0, radius - inset), Handles.color * .6f);
                Handles.Label(rect.max, z.name + " · " + WeatherNames[z.weather]);
                EditorGUI.BeginChangeCheck();
                Vector2 lo = Drag(rect.min, Handles.RectangleHandleCap);
                Vector2 hi = Drag(rect.max, Handles.RectangleHandleCap);
                Vector2 delta = Drag(rect.center, Handles.DotHandleCap) - rect.center;
                if (EditorGUI.EndChangeCheck())
                {
                    z.center = (lo + hi) * .5f + delta;
                    z.size = Vector2.Max(Vector2.one * .01f, hi - lo);
                    lighting.weatherDirty = true;
                    Repaint();
                    SceneView.RepaintAll();
                }
            }
        }

        private static void DrawWeatherOutline(Rect rect, float radius, Color color)
        {
            if (radius <= 0)
            {
                Handles.DrawSolidRectangleWithOutline(rect, Color.clear, color);
                return;
            }
            using (new Handles.DrawingScope(color))
            {
                Vector2 extent = rect.size * .5f - Vector2.one * radius;
                Vector2 normal = Vector2.right;
                for (int i = 0; i < 4; i++)
                {
                    Vector2 tangent = new Vector2(-normal.y, normal.x);
                    Vector2 corner = rect.center + Vector2.Scale(normal + tangent, extent);
                    Vector2 start = rect.center + Vector2.Scale(normal - tangent, extent);
                    Handles.DrawLine(start + normal * radius, corner + normal * radius);
                    Handles.DrawWireArc(corner, Vector3.forward, normal, 90, radius);
                    normal = tangent;
                }
            }
        }

        private void DrawWeatherDifference()
        {
            var curve = lighting.DifferenceCurve;
            float midnight = curve.Evaluate(0);
            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            curve = EditorGUILayout.CurveField("天气差异强度", curve, Color.cyan, new Rect(0, 0, 24, 1));
            if (EditorGUI.EndChangeCheck())
            {
                // Keep both ends of the day at the same value even when editing 24:00.
                if (curve.length > 0)
                {
                    float first = curve.Evaluate(0);
                    float value = Mathf.Approximately(first, midnight) ? curve.Evaluate(24) : first;
                    SetMidnightKey(curve, 0, value);
                    SetMidnightKey(curve, 24, value);
                }
                settings.weather.difference = curve;
                SceneView.RepaintAll();
            }
            if (GUILayout.Button("还原曲线", GUILayout.Width(78)))
            {
                settings.weather.difference = DefaultDifference();
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();
            int minutes = Mathf.FloorToInt(lighting.hour * 60);
            EditorGUILayout.LabelField(settings.cycling ? $"当前 {minutes / 60:00}:{minutes % 60:00} · 天气差异 {lighting.WeatherDifference:P0}" :
                "手动调光使用完整预设，曲线仅在昼夜循环中生效。", EditorStyles.miniLabel);
            EditorGUILayout.LabelField("横轴 0–24 时，纵轴 0 为晴天，1 为完整阴天。", EditorStyles.miniLabel);
        }

        private static void SetMidnightKey(AnimationCurve curve, float time, float value)
        {
            int index = time == 0 ? 0 : curve.length - 1;
            var key = curve[index];
            if (key.time != time) curve.AddKey(new Keyframe(time, value));
            else if (key.value != value)
            {
                key.value = value;
                curve.MoveKey(index, key);
            }
        }

    }
}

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

        [Serializable]
        private sealed class Zone
        {
            public string name;
            public bool enabled = true;
            public int weather, priority;
            public Vector2 center, size;
            public float fade;
        }

        [Serializable]
        private sealed class CloudKey
        {
            public float direct, density, contrast;
            public Color tint;

            public CloudKey(float direct, float density, float contrast, Color tint)
            {
                this.direct = direct;
                this.density = density;
                this.contrast = contrast;
                this.tint = tint;
            }
        }

        [Serializable]
        private sealed class WeatherLayout
        {
            public bool enabled;
            public int background;
            public List<Zone> zones = new List<Zone>();
            public float softness = .85f, ambient = .55f, fill = .25f;
            public Color scatter = new Color(.82f, .88f, 1);
            public CloudKey manual = new CloudKey(.35f, .18f, .25f, new Color32(151, 169, 197, 145));
            // Same hour knots as DefaultDayKeys. Altitude and azimuth are shared.
            public CloudKey[] keys =
            {
                new CloudKey(.15f, .02f, .12f, new Color32(24, 30, 69, 251)),
                new CloudKey(.08f, .04f, .13f, new Color32(51, 57, 85, 234)),
                new CloudKey(.21f, .16f, .16f, new Color32(139, 139, 160, 164)),
                new CloudKey(.31f, .22f, .21f, new Color32(148, 163, 187, 145)),
                new CloudKey(.35f, .18f, .25f, new Color32(160, 176, 199, 132)),
                new CloudKey(.34f, .20f, .22f, new Color32(161, 169, 180, 140)),
                new CloudKey(.24f, .13f, .20f, new Color32(153, 134, 150, 173)),
                new CloudKey(.08f, .06f, .15f, new Color32(70, 66, 105, 222)),
                new CloudKey(.13f, .03f, .12f, new Color32(32, 37, 79, 248))
            };
        }

        [SerializeField] private WeatherLayout weather = new WeatherLayout();
        [SerializeField] private string weatherKey;
        private int selectedZone;
        private bool weatherOpen = true, editZone, editOvercast;
        private RenderTexture weatherMap;
        private Rect weatherBounds;
        private bool weatherDirty = true;
        private readonly List<int> zoneOrder = new List<int>();

        private void CheckWeatherScene(bool reload = false)
        {
            var scene = SceneManager.GetActiveScene();
            string key = "Tidal.Weather.v1/" + Application.dataPath + "/" +
                (string.IsNullOrEmpty(scene.path) ? "session-" + scene.handle : scene.path);
            if (!reload && weatherKey == key) return;
            weatherKey = key;
            weather = EditorPrefs.HasKey(key) ? JsonUtility.FromJson<WeatherLayout>(EditorPrefs.GetString(key))
                                              : new WeatherLayout();
            selectedZone = 0;
            editZone = false;
            weatherDirty = true;
            if (view == 8 && !weather.enabled) view = 0;
            Repaint();
        }

        private void AddWeatherZone(bool half)
        {
            var cam = SceneView.lastActiveSceneView.camera;
            Rect bounds = VisibleBounds(cam);
            float h = bounds.height, w = bounds.width;
            weather.zones.Add(new Zone
            {
                name = "区域 " + (weather.zones.Count + 1),
                center = bounds.center + (half ? Vector2.right * w * .31f : Vector2.zero),
                size = half ? new Vector2(.62f * w, h * 1.3f) : new Vector2(w * .45f, h * .55f),
                fade = Mathf.Min(w, h) * .12f,
                weather = 1 - weather.background
            });
            selectedZone = weather.zones.Count - 1;
            editZone = true;
            weatherDirty = true;
            SceneView.RepaintAll();
        }

        private void DrawWeatherControls()
        {
            CheckWeatherScene();
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            weather.enabled = EditorGUILayout.ToggleLeft("区域天气", weather.enabled, EditorStyles.boldLabel, GUILayout.Width(95));
            if (weather.enabled)
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(view == 8 ? "返回合成" : "天气权重", GUILayout.Width(86)))
                {
                    view = view == 8 ? 0 : 8;
                    SceneView.RepaintAll();
                }
                weatherOpen = GUILayout.Toggle(weatherOpen, "设置", EditorStyles.miniButton, GUILayout.Width(50));
            }
            else if (view == 8) view = 0;
            EditorGUILayout.EndHorizontal();
            if (weather.enabled && weatherOpen)
            {
                EditorGUI.BeginChangeCheck();
                weather.background = EditorGUILayout.Popup("区域外天气", weather.background, WeatherNames);
                using (new EditorGUI.DisabledScope(!SceneView.lastActiveSceneView || !SceneView.lastActiveSceneView.in2DMode))
                {
                    EditorGUILayout.BeginHorizontal();
                    if (GUILayout.Button("新增矩形")) AddWeatherZone(false);
                    if (GUILayout.Button("右半屏放置对照区")) AddWeatherZone(true);
                    EditorGUILayout.EndHorizontal();
                }
                if (weather.zones.Count > 0) DrawZoneSettings();
                else EditorGUILayout.HelpBox("添加对照区可直接比较晴天与阴天。放置后区域固定在地图上。", MessageType.Info);
                if (EditorGUI.EndChangeCheck()) weatherDirty = true;
                if (view == 8) EditorGUILayout.LabelField("黑色为晴天，白色为阴天，灰色为过渡。", EditorStyles.miniLabel);
                editOvercast = EditorGUILayout.Foldout(editOvercast, "阴天光照参数", true);
                if (editOvercast) DrawOvercastSettings();
                EditorGUILayout.BeginHorizontal();
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(SceneManager.GetActiveScene().path)))
                {
                    if (GUILayout.Button("保存到本机（当前场景）"))
                        EditorPrefs.SetString(weatherKey, JsonUtility.ToJson(weather));
                    if (GUILayout.Button("重新读取")) { CheckWeatherScene(true); SceneView.RepaintAll(); }
                }
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.LabelField("下方原有调光参数用于晴天，太阳方向和投影强度共用。", EditorStyles.miniLabel);
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawZoneSettings()
        {
            var zones = weather.zones;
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
            z.priority = EditorGUILayout.IntField("优先级（大值在上）", z.priority);
            EditorGUILayout.BeginHorizontal();
            editZone = GUILayout.Toggle(editZone, "在场景中拖动中心和角点");
            if (GUILayout.Button("移除区域", GUILayout.Width(84)))
            {
                zones.RemoveAt(selectedZone);
                selectedZone = Mathf.Max(0, selectedZone - 1);
                weatherDirty = true;
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawOvercastSettings()
        {
            int index = EditableKey();
            if (cycling)
            {
                int pick = EditorGUILayout.Popup("阴天时刻", index + 1, AtmosphereTimes) - 1;
                if (pick != index)
                {
                    if (pick >= 0) Seek(dayKeys[pick].hour);
                    else
                    {
                        playing = true;
                        lastTick = EditorApplication.timeSinceStartup;
                    }
                    index = pick;
                }
                if (index < 0) EditorGUILayout.LabelField("选择时刻可暂停并调整对应节点。", EditorStyles.miniLabel);
            }
            if (!cycling || index >= 0)
            {
                CloudKey k = cycling ? weather.keys[index] : weather.manual;
                k.direct = EditorGUILayout.Slider("直射倍率", k.direct, 0, 1);
                k.contrast = EditorGUILayout.Slider("光照对比度", k.contrast, 0, 1);
                if (NightBlend >= 1)
                    EditorGUILayout.LabelField("夜间环境色与散射", $"跟随晴天，强度为 {NightGain:P0}");
                else
                {
                    k.density = EditorGUILayout.Slider("散射浓度", k.density, 0, 1);
                    Color tint = EditorGUILayout.ColorField(EnvironmentLabel, k.tint, false, false, false);
                    tint.a = EditorGUILayout.Slider("环境色强度", k.tint.a, 0, 1);
                    k.tint = tint;
                }
            }
            weather.softness = EditorGUILayout.Slider("投影柔化", weather.softness, 0, 1);
            weather.ambient = EditorGUILayout.Slider("环境亮度", weather.ambient, 0, 1);
            weather.fill = EditorGUILayout.Slider("天空补光", weather.fill, 0, 1);
            weather.scatter = EditorGUILayout.ColorField(new GUIContent("散射光色"), weather.scatter, false, false, false);
        }

        private void DrawWeatherHandles(SceneView scene)
        {
            if (!enabledPreview || !scene.in2DMode || !weather.enabled || !weatherOpen || !editZone ||
                selectedZone >= weather.zones.Count || (view != 0 && view != 8)) return;
            var z = weather.zones[selectedZone];
            if (!z.enabled) return;
            Vector2 Drag(Vector2 p, Handles.CapFunction cap) => Handles.Slider2D(p, Vector3.forward,
                Vector3.right, Vector3.up, HandleUtility.GetHandleSize(p) * .085f, cap, Vector2.zero);
            using (new Handles.DrawingScope(z.weather == 1 ? Color.cyan : Color.yellow))
            {
                Rect rect = new Rect(z.center - z.size * .5f, z.size);
                Handles.DrawSolidRectangleWithOutline(rect, Color.clear, Handles.color);
                float inset = FadeWidth(z);
                if (inset > 0)
                    Handles.DrawSolidRectangleWithOutline(new Rect(rect.min + Vector2.one * inset,
                        rect.size - Vector2.one * (2 * inset)), Color.clear, Handles.color * .6f);
                Handles.Label(rect.max, z.name + " · " + WeatherNames[z.weather]);
                EditorGUI.BeginChangeCheck();
                Vector2 lo = Drag(rect.min, Handles.RectangleHandleCap);
                Vector2 hi = Drag(rect.max, Handles.RectangleHandleCap);
                Vector2 delta = Drag(rect.center, Handles.DotHandleCap) - rect.center;
                if (EditorGUI.EndChangeCheck())
                {
                    z.center = (lo + hi) * .5f + delta;
                    z.size = Vector2.Max(Vector2.one * .01f, hi - lo);
                    weatherDirty = true;
                    Repaint();
                    SceneView.RepaintAll();
                }
            }
        }

        private static float FadeWidth(Zone z) => Mathf.Min(z.fade, .5f * Mathf.Min(z.size.x, z.size.y));

        // R = overcast weight. Newer zones win ties. Neither light changes nor
        // time scrubbing invalidate the camera's world-space coverage map.
        private void BindWeatherMap(Rect bounds, int w, int h)
        {
            if (!weather.enabled)
            {
                material.SetTexture("_WeatherMap", Texture2D.blackTexture);
                return;
            }
            if (!weatherMap || weatherMap.width != w || weatherMap.height != h)
            {
                DestroyImmediate(weatherMap);
                weatherMap = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                {
                    hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                weatherDirty = true;
            }
            if (weatherDirty || bounds != weatherBounds || !weatherMap.IsCreated())
            {
                zoneOrder.Clear();
                for (int i = 0; i < weather.zones.Count; i++)
                {
                    var z = weather.zones[i];
                    if (z.enabled && bounds.Overlaps(new Rect(z.center - z.size * .5f, z.size))) zoneOrder.Add(i);
                }
                zoneOrder.Sort((a, b) =>
                {
                    int cmp = weather.zones[a].priority.CompareTo(weather.zones[b].priority);
                    return cmp != 0 ? cmp : a.CompareTo(b);
                });
                var old = RenderTexture.active;
                try
                {
                    RenderTexture.active = weatherMap;
                    GL.Clear(false, true, weather.background == 1 ? Color.white : Color.black);
                    material.SetVector("_WeatherBounds", new Vector4(bounds.x, bounds.y, bounds.width, bounds.height));
                    foreach (int i in zoneOrder)
                    {
                        var z = weather.zones[i];
                        material.SetVector("_WeatherRect", new Vector4(z.center.x, z.center.y, z.size.x * .5f, z.size.y * .5f));
                        material.SetVector("_WeatherEdge", new Vector4(FadeWidth(z), z.weather, 0, 0));
                        Graphics.Blit(Texture2D.whiteTexture, weatherMap, material, 9);
                    }
                    weatherBounds = bounds;
                    weatherDirty = false;
                }
                finally { RenderTexture.active = old; }
            }
            material.SetTexture("_WeatherMap", weatherMap);
        }

        private Sky CloudySky()
        {
            if (!cycling)
            {
                var k = weather.manual;
                return new Sky(elevation, k.direct, k.density, k.contrast, k.tint);
            }
            int i = DayInterval(hour, out float t);
            var a = weather.keys[i];
            var b = weather.keys[(i + 1) % weather.keys.Length];
            float density = Mathf.Lerp(a.density, b.density, t);
            return new Sky(CurrentElevation, Mathf.Lerp(a.direct, b.direct, t),
                Mathf.Lerp(density, CurrentDensity * NightGain, NightBlend),
                Mathf.Lerp(a.contrast, b.contrast, t),
                Color.Lerp(a.tint, b.tint, t));
        }

        private static Color AmbientGain(Color tint) => Color.Lerp(Color.white,
            QualitySettings.activeColorSpace == ColorSpace.Linear ? tint.linear : tint, tint.a);

        // Match the night keys from 19:30 through 05:00. The dawn and dusk
        // intervals have different durations. Manual lighting stays independent.
        private const float NightGain = .8f;
        private float NightBlend => !cycling ? 0 : Mathf.SmoothStep(0, 1,
            hour < 12 ? 6 - hour : (hour - 18) / 1.5f);

        private Color OvercastGain(Color tint)
        {
            // Scale the final RGB multiplier, including its white component.
            // Scaling the tint alone would change hue on dark ground.
            Color night = AmbientGain(CurrentSkyTint) * NightGain;
            return Color.Lerp(AmbientGain(tint), night, NightBlend);
        }

        private void BindOvercast(Sky cloudy)
        {
            material.SetVector("_CloudGain", OvercastGain(cloudy.tint));
            material.SetVector("_CloudLight", new Vector4(strength * cloudy.direct, cloudy.density,
                lightTint * cloudy.direct, cloudy.contrast * cloudy.direct));
            material.SetVector("_CloudFill", new Vector4(weather.ambient, weather.fill, softness, weather.softness));
            Color scatter = QualitySettings.activeColorSpace == ColorSpace.Linear ? weather.scatter.linear : weather.scatter;
            material.SetVector("_CloudAir", Color.Lerp(scatter, new Color(.39f, .57f, 1), MoonWeight));
        }
    }
}

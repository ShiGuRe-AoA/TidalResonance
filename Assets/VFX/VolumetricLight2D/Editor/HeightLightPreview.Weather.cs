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
            public float roundness = .85f, irregularity = .35f;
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
            public bool hasEdgeSettings;
            public AnimationCurve difference;
            public List<Zone> zones = new List<Zone>();
            public float softness = .85f, ambient = .55f, fill = .25f;
            public float contactSoftness, softDistance = DefaultSoftDistance;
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
        private bool zonesOpen = true, editZone;
        private RenderTexture weatherMap;
        private Rect weatherBounds;
        private bool weatherDirty = true;
        private readonly List<int> zoneOrder = new List<int>();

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
            weather = EditorPrefs.HasKey(key) ? JsonUtility.FromJson<WeatherLayout>(EditorPrefs.GetString(key))
                                              : new WeatherLayout();
            EnsureEdgeSettings();
            selectedZone = 0;
            editZone = false;
            weatherDirty = true;
            if (view == 8 && !weather.enabled) view = 0;
            Repaint();
        }

        // Older saved layouts and open windows predate the two edge fields.
        private void EnsureEdgeSettings()
        {
            // Layouts saved before distance-based penumbrae only store the far softness.
            if (weather.softDistance <= 0) weather.softDistance = DefaultSoftDistance;
            if (weather.hasEdgeSettings) return;
            var defaults = new Zone();
            foreach (var z in weather.zones)
            {
                z.roundness = defaults.roundness;
                z.irregularity = defaults.irregularity;
            }
            weather.hasEdgeSettings = true;
            weatherDirty = true;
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
            EditorGUILayout.BeginHorizontal();
            weather.enabled = EditorGUILayout.ToggleLeft("区域天气", weather.enabled, EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(SceneManager.GetActiveScene().path)))
            {
                if (GUILayout.Button("保存到本机", GUILayout.Width(88)))
                    EditorPrefs.SetString(weatherKey, JsonUtility.ToJson(weather));
                if (GUILayout.Button("重新读取", GUILayout.Width(74)))
                {
                    CheckWeatherScene(true);
                    SceneView.RepaintAll();
                }
            }
            EditorGUILayout.EndHorizontal();
            if (!weather.enabled)
            {
                if (view == 8) view = 0;
                EditorGUILayout.HelpBox("启用后可划定天气区域并调整昼夜差异。阴天光照在「调色」页设置。", MessageType.Info);
                return;
            }

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("昼夜天气差异", EditorStyles.boldLabel);
            DrawWeatherDifference();
            EditorGUILayout.EndVertical();

            zonesOpen = EditorGUILayout.Foldout(zonesOpen, $"天气区域（{weather.zones.Count}）", true);
            if (zonesOpen)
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
            }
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
                weatherDirty = true;
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawOvercastSettings()
        {
            EditorGUILayout.LabelField("投影与补光", EditorStyles.boldLabel);
            DrawShadowSoftness(ref weather.contactSoftness, ref weather.softness, ref weather.softDistance);
            weather.ambient = EditorGUILayout.Slider("环境亮度", weather.ambient, 0, 1);
            weather.fill = EditorGUILayout.Slider("天空补光", weather.fill, 0, 1);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("直射、散射与环境色", EditorStyles.boldLabel);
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
                k.density = EditorGUILayout.Slider("散射浓度", k.density, 0, 1);
                Color tint = EditorGUILayout.ColorField(EnvironmentLabel, k.tint, false, false, false);
                tint.a = EditorGUILayout.Slider("环境色强度", k.tint.a, 0, 1);
                k.tint = tint;
            }
            weather.scatter = EditorGUILayout.ColorField(new GUIContent("散射光色"), weather.scatter, false, false, false);
            EditorGUILayout.EndVertical();
        }

        private void DrawWeatherHandles(SceneView scene)
        {
            if (!enabledPreview || !scene.in2DMode || !weather.enabled || panel != Panel.Weather || !zonesOpen || !editZone ||
                selectedZone >= weather.zones.Count || (view != 0 && view != 8)) return;
            var z = weather.zones[selectedZone];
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
                    weatherDirty = true;
                    Repaint();
                    SceneView.RepaintAll();
                }
            }
        }

        private static float CornerRadius(Zone z) => .5f * Mathf.Min(z.size.x, z.size.y) * Mathf.Clamp01(z.roundness);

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
                        material.SetVector("_WeatherEdge", new Vector4(FadeWidth(z), z.weather, CornerRadius(z), z.irregularity));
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
                density,
                Mathf.Lerp(a.contrast, b.contrast, t),
                Color.Lerp(a.tint, b.tint, t));
        }

        private static Color AmbientGain(Color tint) => Color.Lerp(Color.white,
            QualitySettings.activeColorSpace == ColorSpace.Linear ? tint.linear : tint, tint.a);

        private static AnimationCurve DefaultDifference() => new AnimationCurve(
            new Keyframe(0, .15f), new Keyframe(5, .15f), new Keyframe(8, 1),
            new Keyframe(16, 1), new Keyframe(20, .15f), new Keyframe(24, .15f));

        // Old scene preferences predate the curve. Also handle an emptied curve.
        private AnimationCurve DifferenceCurve
        {
            get
            {
                if (weather.difference == null || weather.difference.length == 0)
                    weather.difference = DefaultDifference();
                return weather.difference;
            }
        }

        private float DifferenceAt(float time) => Mathf.Clamp01(DifferenceCurve.Evaluate(time));
        private float WeatherDifference => cycling ? DifferenceAt(hour) : 1f;

        private void DrawWeatherDifference()
        {
            var curve = DifferenceCurve;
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
                weather.difference = curve;
                SceneView.RepaintAll();
            }
            if (GUILayout.Button("还原曲线", GUILayout.Width(78)))
            {
                weather.difference = DefaultDifference();
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();
            int minutes = Mathf.FloorToInt(hour * 60);
            EditorGUILayout.LabelField(cycling ? $"当前 {minutes / 60:00}:{minutes % 60:00} · 天气差异 {WeatherDifference:P0}" :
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

        private void BindOvercast(Sky cloudy)
        {
            material.SetFloat("_WeatherDifference", WeatherDifference);
            material.SetVector("_CloudGain", AmbientGain(cloudy.tint));
            material.SetVector("_CloudLight", new Vector4(strength * cloudy.direct, cloudy.density,
                lightTint * cloudy.direct, cloudy.contrast * cloudy.direct));
            material.SetVector("_CloudFill", new Vector4(weather.ambient, weather.fill, softness, weather.softness));
            material.SetVector("_Penumbra", new Vector4(contactSoftness, weather.contactSoftness,
                softDistance, weather.softDistance));
            Color scatter = QualitySettings.activeColorSpace == ColorSpace.Linear ? weather.scatter.linear : weather.scatter;
            material.SetVector("_CloudAir", Color.Lerp(scatter, new Color(.39f, .57f, 1), MoonWeight));
        }
    }
}

using TidalResonance.VFX;
using static TidalResonance.VFX.HeightLightSettings;
using static TidalResonance.VFX.HeightLightRenderer;
using UnityEditor;
using UnityEngine;

namespace TidalResonance.Editor
{
    internal sealed partial class HeightLightPreview
    {
        private static readonly string[] LightingModes = { "手动调光", "昼夜循环" };
        private bool playing;
        private int daySeconds = 120;
        private double lastTick;

        private static readonly string[] AtmosphereTimes = BuildTimeLabels();
        private static readonly GUIContent EnvironmentLabel = new GUIContent("环境色（RGB 乘算）", "在全局色之后、空气散射之前逐通道相乘。白色或强度为 0 时保持原样，黑色且强度为 1 时仅保留散射光。");
        private static readonly GUIContent AtmosphereLabel = new GUIContent("散射与环境色", "选中预设时刻后暂停并调整该时刻的参数。可保存到运行时配置。");
        private static readonly GUIContent AirColorLabel = new GUIContent("散射光色", "色块显示遮挡和浓度计算前的光色。百分比为日光与月光的混合权重。");
        private void DrawShaftVisibility()
        {
            EditorGUILayout.BeginHorizontal();
            settings.shaftVisibility = EditorGUILayout.CurveField(new GUIContent("光束可见度", "横轴为 06:00–18:00，纵轴为光束强度倍率。不会减弱地面云影和雾层消光。"), lighting.ShaftCurve,
                Color.yellow, new Rect(6, 0, 12, 1));
            if (GUILayout.Button("还原", GUILayout.Width(46))) settings.shaftVisibility = DefaultShaftVisibility();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField($"光束倾角 {lighting.ShaftAngle:0.#}°   可见度 {lighting.ShaftVisibility:P0}   仅影响空中光束", EditorStyles.miniLabel);
        }

        private static string[] BuildTimeLabels()
        {
            var labels = new string[DefaultDayKeys.Length + 1];
            labels[0] = "实时预览";
            for (int i = 0; i < DefaultDayKeys.Length; ++i)
            {
                int minutes = Mathf.RoundToInt(DefaultDayKeys[i].hour * 60);
                labels[i + 1] = $"{minutes / 60:00}:{minutes % 60:00}";
            }
            return labels;
        }

        private void TickDay()
        {
            bool advanceDay = settings.cycling && playing;
            bool drift = settings.cloudSpeed != 0 && (lighting.view == CloudFlowView ||
                (settings.cloudRays && (lighting.view == 0 || lighting.view == 2 || lighting.view == 3 || lighting.view == 7)));
            double now = EditorApplication.timeSinceStartup;
            double elapsed = now - lastTick;
            if (elapsed < 1.0 / 30) return;
            lastTick = now;
            if (!enabledPreview || (!advanceDay && !drift)) return;
            if (drift) lighting.cloudTravel += settings.cloudSpeed * Mathf.Min((float)elapsed, .1f);
            if (advanceDay)
            {
                lighting.SetHour(lighting.hour + (float)(elapsed * 24 / daySeconds));
                Repaint();
            }
            if (lighting.view != 4) SceneView.RepaintAll();
        }

        private void Seek(float time)
        {
            playing = false;
            lighting.SetHour(time);
            SceneView.RepaintAll();
        }

        private int EditableKey()
        {
            if (!settings.cycling || playing) return -1;
            for (int i = 0; i < settings.dayKeys.Length; ++i)
                if (Mathf.Approximately(lighting.hour, settings.dayKeys[i].hour)) return i;
            return -1;
        }

        private void SetAtmosphere(float density, Color tint)
        {
            if (!settings.cycling)
            {
                settings.fog = density;
                settings.manualTint = tint;
                return;
            }
            int key = EditableKey();
            if (key < 0) return;
            Sky old = settings.dayKeys[key].light;
            settings.dayKeys[key].light = new Sky(old.altitude, old.direct, density, old.contrast, tint);
            lighting.SetHour(lighting.hour);
        }

        private void DrawAtmosphere()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(AtmosphereLabel, EditorStyles.boldLabel);
            if (settings.cycling)
            {
                int key = EditableKey();
                int selected = EditorGUILayout.Popup(key + 1, AtmosphereTimes, GUILayout.Width(110)) - 1;
                if (selected != key)
                {
                    if (selected >= 0) Seek(settings.dayKeys[selected].hour);
                    else
                    {
                        playing = true;
                        lastTick = EditorApplication.timeSinceStartup;
                    }
                }
            }
            int edit = EditableKey();
            bool locked = settings.cycling && edit < 0;
            using (new EditorGUI.DisabledScope(locked))
            {
                if (GUILayout.Button("还原", GUILayout.Width(46)))
                {
                    if (settings.cycling)
                    {
                        Sky original = DefaultDayKeys[edit].light;
                        SetAtmosphere(original.density, original.tint);
                    }
                    else SetAtmosphere(.48f, Color.clear);
                    SceneView.RepaintAll();
                }
            }
            EditorGUILayout.EndHorizontal();

            Rect row = EditorGUILayout.GetControlRect();
            Rect field = EditorGUI.PrefixLabel(row, AirColorLabel);
            Color air = lighting.AirColor;
            EditorGUI.DrawRect(new Rect(field.x, field.y + 2, 38, field.height - 4),
                QualitySettings.activeColorSpace == ColorSpace.Linear ? air.gamma : air);
            field.xMin += 44;
            int moon = Mathf.RoundToInt(100 * lighting.MoonWeight);
            EditorGUI.LabelField(field, $"日光 {100 - moon}%   月光 {moon}%");

            Color tint = lighting.CurrentSkyTint;
            if (locked)
            {
                EditorGUILayout.LabelField("散射浓度", lighting.CurrentDensity.ToString("0.000"));
                Rect swatch = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), EnvironmentLabel);
                EditorGUI.DrawRect(new Rect(swatch.x, swatch.y + 2, 38, swatch.height - 4),
                    new Color(tint.r, tint.g, tint.b));
                swatch.xMin += 44;
                EditorGUI.LabelField(swatch, "#" + ColorUtility.ToHtmlStringRGB(tint));
                EditorGUILayout.LabelField("环境色强度", $"{tint.a:P1}");
            }
            else
            {
                EditorGUI.BeginChangeCheck();
                float density = EditorGUILayout.Slider("散射浓度", lighting.CurrentDensity, 0, 1);
                Color color = EditorGUILayout.ColorField(EnvironmentLabel, tint, true, false, false);
                color.a = EditorGUILayout.Slider("环境色强度", tint.a, 0, 1);
                if (EditorGUI.EndChangeCheck()) SetAtmosphere(density, color);
            }
            if (settings.cycling) EditorGUILayout.LabelField(locked ? "选择时刻可暂停并调整该时刻的参数" : "前后时段会平滑过渡，保存配置后可用于运行时", EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
        }

        private bool showDayKeys;
        private static readonly GUIContent DifferenceColumn = new GUIContent("差异", "该时刻的天气差异强度，实际混合比例还会乘以区域权重");
        private static readonly GUIContent[] KeyColumns =
        {
            new GUIContent("时刻", "点击时间暂停并预览该时刻"),
            new GUIContent("方位", "在光照页的昼夜角度节点中调整"),
            new GUIContent("高度", "太阳或月亮的高度角"),
            new GUIContent("直射", "投影强度与亮部染色共同使用的倍率"),
            new GUIContent("对比", "预设光照对比度，仅在跟随昼夜时生效"),
            new GUIContent("散射", "空气散射浓度"),
            new GUIContent("环境色", "色块为原色，百分比为环境色强度")
        };

        private void DrawPresetTable(bool overcast)
        {
            int tintColumn = overcast ? 7 : 6;
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            Rect row = EditorGUILayout.GetControlRect();
            float step = (row.width - 50 - 66) / (tintColumn - 1);
            Rect Cell(int column)
            {
                if (column == 0) return new Rect(row.x, row.y, 48, row.height);
                return new Rect(row.x + 50 + (column - 1) * step, row.y, column == tintColumn ? 66 : step, row.height);
            }

            for (int c = 0; c < KeyColumns.Length - 1; c++)
                GUI.Label(Cell(c), KeyColumns[c], EditorStyles.centeredGreyMiniLabel);
            if (overcast) GUI.Label(Cell(6), DifferenceColumn, EditorStyles.centeredGreyMiniLabel);
            GUI.Label(Cell(tintColumn), KeyColumns[6], EditorStyles.centeredGreyMiniLabel);
            int selected = EditableKey();
            for (int i = 0; i < settings.dayKeys.Length; i++)
            {
                row = EditorGUILayout.GetControlRect();
                var key = settings.dayKeys[i];
                Sky light = key.light;
                if (overcast)
                {
                    CloudKey cloud = settings.weather.keys[i];
                    light = new Sky(light.altitude, cloud.direct, cloud.density, cloud.contrast, cloud.tint);
                }
                if (i == selected) EditorGUI.DrawRect(row, new Color(.25f, .56f, .9f, .24f));
                if (GUI.Button(Cell(0), AtmosphereTimes[i + 1], EditorStyles.miniButton)) Seek(key.hour);
                GUI.Label(Cell(1), $"{settings.orbit[i].azimuth:0.#}°", EditorStyles.centeredGreyMiniLabel);
                GUI.Label(Cell(2), $"{settings.orbit[i].altitude:0.#}°", EditorStyles.centeredGreyMiniLabel);
                GUI.Label(Cell(3), light.direct.ToString("0.00"), EditorStyles.centeredGreyMiniLabel);
                GUI.Label(Cell(4), light.contrast.ToString("0.00"), EditorStyles.centeredGreyMiniLabel);
                GUI.Label(Cell(5), light.density.ToString("0.00"), EditorStyles.centeredGreyMiniLabel);
                if (overcast)
                    GUI.Label(Cell(6), $"{lighting.DifferenceAt(key.hour) * 100:0}%", EditorStyles.centeredGreyMiniLabel);
                Rect swatch = Cell(tintColumn);
                Color tint = light.tint;
                EditorGUI.DrawRect(new Rect(swatch.x + 2, row.y + 3, 15, row.height - 6),
                    new Color(tint.r, tint.g, tint.b));
                swatch.xMin += 17;
                GUI.Label(swatch, new GUIContent($"{tint.a * 100:0.#}%", "#" + ColorUtility.ToHtmlStringRGB(tint)),
                    EditorStyles.centeredGreyMiniLabel);
            }
            if (overcast)
                EditorGUILayout.LabelField("表中为阴天预设值，实际光照按差异曲线与区域权重混合。", EditorStyles.miniLabel);
            else if (!settings.followDayContrast)
                EditorGUILayout.LabelField($"对比度已手动固定为 {settings.contrast:0.00}，表中显示预设值。", EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
        }

        private void DrawLightingMode()
        {
            bool cycle = GUILayout.Toolbar(settings.cycling ? 1 : 0, LightingModes) == 1;
            if (cycle != settings.cycling)
            {
                settings.cycling = playing = cycle;
                lastTick = EditorApplication.timeSinceStartup;
                lighting.SetHour(lighting.hour);
                SceneView.RepaintAll();
            }
            if (!settings.cycling)
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("晨雾")) SetSun(65, 21, .72f);
                if (GUILayout.Button("正午")) SetSun(170, 82, .14f);
                if (GUILayout.Button("斜阳")) SetSun(310, 32, .48f);
                EditorGUILayout.EndHorizontal();
                settings.direction = EditorGUILayout.Slider("太阳方位角", settings.direction, 0, 360);
                settings.elevation = EditorGUILayout.Slider("太阳高度角", settings.elevation, 15, 90);
                return;
            }

            DrawClock();
        }

        internal void DrawClock()
        {
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(playing ? "暂停" : "播放", GUILayout.Width(56)))
            {
                playing = !playing;
                lastTick = EditorApplication.timeSinceStartup;
            }
            int minutes = Mathf.Min(1439, Mathf.FloorToInt(lighting.hour * 60 + .0001f));
            GUILayout.Label($"{minutes / 60:00}:{minutes % 60:00}", EditorStyles.boldLabel, GUILayout.Width(48));
            EditorGUI.BeginChangeCheck();
            float time = GUILayout.HorizontalSlider(minutes, 0, 1439);
            if (EditorGUI.EndChangeCheck()) Seek(Mathf.Round(time) / 60f);
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("日出 06:00")) Seek(6);
            if (GUILayout.Button("正午 12:00")) Seek(12);
            if (GUILayout.Button("日落 18:00")) Seek(18);
            if (GUILayout.Button("午夜 00:00")) Seek(0);
            EditorGUILayout.EndHorizontal();
        }

        private void DrawExposure()
        {
            if (settings.dayExposure == null || settings.dayExposure.length == 0) settings.dayExposure = DefaultExposure();
            float midnight = settings.dayExposure.Evaluate(0);
            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            settings.dayExposure = EditorGUILayout.CurveField("昼夜曝光倍率", settings.dayExposure, Color.yellow, new Rect(0, 0, 24, 2));
            if (EditorGUI.EndChangeCheck() && settings.dayExposure != null && settings.dayExposure.length > 0)
            {
                float first = settings.dayExposure.Evaluate(0);
                SetMidnightKey(settings.dayExposure, 0, first == midnight ? settings.dayExposure.Evaluate(24) : first);
                SetMidnightKey(settings.dayExposure, 24, settings.dayExposure.Evaluate(0));
            }
            if (GUILayout.Button("还原", GUILayout.Width(46))) settings.dayExposure = DefaultExposure();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField($"当前曝光 {lighting.DayExposure:0.00}×   横轴 0–24 时，1× 保持原亮度", EditorStyles.miniLabel);
        }

        private bool showOrbit = true;

        private static AnimationCurve DrawEase(Rect rect, AnimationCurve curve, Color color, bool linear)
        {
            EditorGUI.BeginChangeCheck();
            curve = EditorGUI.CurveField(rect, curve, color, new Rect(0, 0, 1, 1));
            if (!EditorGUI.EndChangeCheck()) return curve;
            if (curve == null || curve.length == 0)
                return linear ? AnimationCurve.Linear(0, 0, 1, 1) : AnimationCurve.EaseInOut(0, 0, 1, 1);
            // Endpoints belong to the adjacent angle fields. Preserve artist-authored tangents.
            for (int i = curve.length - 1; i >= 0; i--)
                if (curve[i].time < 0 || curve[i].time > 1) curve.RemoveKey(i);
            if (curve.length == 0) curve.AddKey(0, 0);
            SetMidnightKey(curve, 0, 0);
            SetMidnightKey(curve, 1, 1);
            return curve;
        }

        private void DrawOrbit()
        {
            showOrbit = EditorGUILayout.Foldout(showOrbit, "昼夜角度节点与区间曲线", true);
            if (!showOrbit) return;
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("点击时刻预览。曲线控制本行到下一行的进度，末行接回午夜。", EditorStyles.wordWrappedMiniLabel);
            Rect row = EditorGUILayout.GetControlRect();
            Rect Cell(int column)
            {
                float width = (row.width - 50) / 4;
                return column == 0 ? new Rect(row.x, row.y, 47, row.height)
                    : new Rect(row.x + 50 + (column - 1) * width, row.y, width - 3, row.height);
            }
            GUI.Label(Cell(0), "时刻", EditorStyles.centeredGreyMiniLabel);
            GUI.Label(Cell(1), "方位角°", EditorStyles.centeredGreyMiniLabel);
            GUI.Label(Cell(2), "方位曲线", EditorStyles.centeredGreyMiniLabel);
            GUI.Label(Cell(3), "高度角°", EditorStyles.centeredGreyMiniLabel);
            GUI.Label(Cell(4), "高度曲线", EditorStyles.centeredGreyMiniLabel);
            EditorGUI.BeginChangeCheck();
            for (int i = 0; i < settings.orbit.Length; i++)
            {
                var key = settings.orbit[i];
                row = EditorGUILayout.GetControlRect(false, 22);
                if (lighting.hour >= settings.dayKeys[i].hour &&
                    (i + 1 == settings.orbit.Length || lighting.hour < settings.dayKeys[i + 1].hour))
                    EditorGUI.DrawRect(row, new Color(.25f, .56f, .9f, .24f));
                if (GUI.Button(Cell(0), AtmosphereTimes[i + 1], EditorStyles.miniButton))
                    Seek(settings.dayKeys[i].hour);
                key.azimuth = Mathf.Clamp(EditorGUI.DelayedFloatField(Cell(1), key.azimuth), 0, 360);
                key.azimuthEase = DrawEase(Cell(2), key.azimuthEase, Color.cyan, true);
                key.altitude = Mathf.Clamp(EditorGUI.DelayedFloatField(Cell(3), key.altitude), 15, 90);
                key.altitudeEase = DrawEase(Cell(4), key.altitudeEase, Color.yellow, false);
            }
            bool changed = EditorGUI.EndChangeCheck();
            EditorGUILayout.LabelField("横轴为时段进度，纵轴为角度变化比例（0–1）。方位沿最短弧变化。", EditorStyles.wordWrappedMiniLabel);
            if (GUILayout.Button("还原全部角度和区间曲线"))
            {
                settings.orbit = null;
                changed = true;
            }
            if (changed) Seek(lighting.hour);
            EditorGUILayout.LabelField("用窗口顶部「更新配置」或「另存运行时配置」保存。", EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
        }

        private void DrawDaySettings()
        {
            EditorGUILayout.LabelField("昼夜循环", EditorStyles.boldLabel);
            daySeconds = EditorGUILayout.IntSlider("每昼夜（秒）", daySeconds, 10, 600);
            DrawOrbit();
            DrawExposure();
            EditorGUILayout.LabelField($"方位角 {lighting.CurrentDirection:0.#}°   高度角 {lighting.CurrentElevation:0.#}°   晴天直射倍率 {lighting.sky.direct:0.00}");
            EditorGUILayout.LabelField($"晴天投影 {settings.strength * lighting.sky.direct:0.00} → {Mathf.Min(settings.strength, settings.farStrength) * lighting.sky.direct:0.00}   亮部染色 {settings.lightTint * lighting.sky.direct:0.00}   预设对比度 {lighting.sky.contrast:0.00}");
        }
    }
}

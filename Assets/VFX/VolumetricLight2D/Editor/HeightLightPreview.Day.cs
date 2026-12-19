using UnityEditor;
using UnityEngine;

namespace TidalResonance.Editor
{
    internal sealed partial class HeightLightPreview
    {
        private static readonly string[] LightingModes = { "手动调光", "昼夜循环" };
        private bool cycling, playing;
        private float hour = 8;
        private int daySeconds = 120;
        private double lastTick;

        private readonly struct Sky
        {
            public readonly float altitude, direct, density, contrast;
            public readonly Color tint;

            public Sky(float altitude, float direct, float density, float contrast, Color tint)
            {
                this.altitude = altitude;
                this.direct = direct;
                this.density = density;
                this.contrast = contrast;
                this.tint = tint;
            }
        }

        // One continuous orbit, east at 06:00 and west at 18:00. The low
        // arc represents moonlight. Keep rays inside the preview's 15° limit.
        private static float Azimuth(float time) => time * 15;
        private float CurrentDirection => cycling ? Azimuth(hour) : direction;
        private float CurrentElevation => cycling ? sky.altitude : elevation;
        private Sky sky;

        private static readonly (float hour, Sky light)[] DefaultDayKeys =
        {
            ( 0, new Sky(46, .42f, .04f, .20f, new Color32(16, 16, 112, 250))),
            ( 5, new Sky(16, .15f, .06f, .22f, new Color32(37, 36, 133, 229))),
            ( 6, new Sky(15, .65f, .36f, .25f, new Color32(244, 164, 161, 57))),
            ( 8, new Sky(34, .95f, .47f, .45f, new Color32(255, 206, 146, 20))),
            (12, new Sky(82, 1,    .14f, .70f, new Color32(255, 244, 211, 0))),
            (16, new Sky(34, 1,    .32f, .55f, new Color32(255, 186, 93, 25))),
            (18, new Sky(15, .82f, .23f, .65f, new Color32(212, 81, 44, 94))),
            (19.5f, new Sky(19, .19f, .09f, .32f, new Color32(68, 44, 126, 202))),
            (22, new Sky(38, .38f, .05f, .22f, new Color32(22, 25, 116, 246)))
        };

        private readonly (float hour, Sky light)[] dayKeys = ((float hour, Sky light)[])DefaultDayKeys.Clone();
        private static readonly string[] AtmosphereTimes = BuildTimeLabels();
        private static readonly GUIContent EnvironmentLabel = new GUIContent("环境色（RGB 乘算）", "在全局色之后、空气散射之前逐通道相乘。白色或强度为 0 时保持原样，黑色且强度为 1 时仅保留散射光。");
        private static readonly GUIContent AtmosphereLabel = new GUIContent("散射与环境色", "选中预设时刻后暂停并调整该时刻的参数。调整仅在当前窗口内有效。");
        private static readonly GUIContent AirColorLabel = new GUIContent("散射光色", "色块显示遮挡和浓度计算前的光色。百分比为日光与月光的混合权重。");
        private Color manualTint = Color.clear;
        private float CurrentDensity => cycling ? sky.density : fog;
        private Color CurrentSkyTint => cycling ? sky.tint : manualTint;
        private float MoonWeight => cycling ? Mathf.SmoothStep(0, 1, (Mathf.Abs(hour - 12) - 6) / 1.5f) : 0;

        // Screen-space inclination from the right horizon. The sprite height
        // already contributes one vertical unit per unit of sampled height.
        private float ShaftAngle => Mathf.Lerp(15, 165, (hour - 6) / 12);
        private Vector2 DayShaftSlope => new Vector2(Mathf.Tan((90 - ShaftAngle) * Mathf.Deg2Rad), 0);

        private AnimationCurve shaftVisibility;
        private static AnimationCurve DefaultShaftVisibility()
        {
            float[] weights = { 1, .95f, .75f, .50f, .25f, .10f, .05f };
            var keys = new Keyframe[13];
            for (int i = 0; i < keys.Length; ++i)
            {
                int k = 6 - Mathf.Abs(i - 6);
                float tangent = k == 0 || k == 6 ? 0 : .5f * (weights[k + 1] - weights[k - 1]);
                if (i > 6) tangent = -tangent;
                keys[i] = new Keyframe(6 + i, weights[k], tangent, tangent);
            }
            return new AnimationCurve(keys);
        }

        private AnimationCurve ShaftCurve
        {
            get
            {
                if (shaftVisibility == null || shaftVisibility.length == 0)
                    shaftVisibility = DefaultShaftVisibility();
                return shaftVisibility;
            }
        }

        private float ShaftVisibility => cycling ? Mathf.Clamp01(ShaftCurve.Evaluate(Mathf.Clamp(hour, 6, 18))) : 1;

        private void DrawShaftVisibility()
        {
            EditorGUILayout.BeginHorizontal();
            shaftVisibility = EditorGUILayout.CurveField(new GUIContent("光束可见度", "横轴为 06:00–18:00，纵轴为光束强度倍率。不会减弱地面云影和雾层消光。"), ShaftCurve,
                Color.yellow, new Rect(6, 0, 12, 1));
            if (GUILayout.Button("还原", GUILayout.Width(46))) shaftVisibility = DefaultShaftVisibility();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField($"光束倾角 {ShaftAngle:0.#}°   可见度 {ShaftVisibility:P0}   仅影响空中光束", EditorStyles.miniLabel);
        }

        // These are project-space values, shared by the shader and the display swatch.
        private Color AirColor
        {
            get
            {
                Color sun = Color.Lerp(new Color(1, .59f, .24f), new Color(1, .95f, .81f), CurrentElevation / 90);
                return Color.Lerp(sun, new Color(.39f, .57f, 1), MoonWeight);
            }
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

        private int DayInterval(float time, out float t)
        {
            int i = 0;
            while (i + 1 < dayKeys.Length && time >= dayKeys[i + 1].hour) i++;
            float end = i + 1 < dayKeys.Length ? dayKeys[i + 1].hour : 24;
            t = Mathf.SmoothStep(0, 1, (time - dayKeys[i].hour) / (end - dayKeys[i].hour));
            return i;
        }

        private void SetHour(float time)
        {
            hour = Mathf.Repeat(time, 24);
            int i = DayInterval(hour, out float t);
            var a = dayKeys[i];
            var b = dayKeys[(i + 1) % dayKeys.Length];
            sky = new Sky(Mathf.Lerp(a.light.altitude, b.light.altitude, t),
                Mathf.Lerp(a.light.direct, b.light.direct, t),
                Mathf.Lerp(a.light.density, b.light.density, t),
                Mathf.Lerp(a.light.contrast, b.light.contrast, t), Color.Lerp(a.light.tint, b.light.tint, t));
        }

        private void TickDay()
        {
            bool advanceDay = cycling && playing;
            bool drift = cloudSpeed != 0 && (view == CloudFlowView ||
                (cloudRays && (view == 0 || view == 2 || view == 3 || view == 7)));
            double now = EditorApplication.timeSinceStartup;
            double elapsed = now - lastTick;
            if (elapsed < 1.0 / 30) return;
            lastTick = now;
            if (!enabledPreview || (!advanceDay && !drift)) return;
            if (drift) cloudTravel += cloudSpeed * Mathf.Min((float)elapsed, .1f);
            if (advanceDay)
            {
                SetHour(hour + (float)(elapsed * 24 / daySeconds));
                Repaint();
            }
            if (view != 4) SceneView.RepaintAll();
        }

        private void Seek(float time)
        {
            playing = false;
            SetHour(time);
            SceneView.RepaintAll();
        }

        private int EditableKey()
        {
            if (!cycling || playing) return -1;
            for (int i = 0; i < dayKeys.Length; ++i)
                if (Mathf.Approximately(hour, dayKeys[i].hour)) return i;
            return -1;
        }

        private void SetAtmosphere(float density, Color tint)
        {
            if (!cycling)
            {
                fog = density;
                manualTint = tint;
                return;
            }
            int key = EditableKey();
            if (key < 0) return;
            Sky old = dayKeys[key].light;
            dayKeys[key].light = new Sky(old.altitude, old.direct, density, old.contrast, tint);
            SetHour(hour);
        }

        private void DrawAtmosphere()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(AtmosphereLabel, EditorStyles.boldLabel);
            if (cycling)
            {
                int key = EditableKey();
                int selected = EditorGUILayout.Popup(key + 1, AtmosphereTimes, GUILayout.Width(110)) - 1;
                if (selected != key)
                {
                    if (selected >= 0) Seek(dayKeys[selected].hour);
                    else
                    {
                        playing = true;
                        lastTick = EditorApplication.timeSinceStartup;
                    }
                }
            }
            int edit = EditableKey();
            bool locked = cycling && edit < 0;
            using (new EditorGUI.DisabledScope(locked))
            {
                if (GUILayout.Button("还原", GUILayout.Width(46)))
                {
                    if (cycling)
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
            Color air = AirColor;
            EditorGUI.DrawRect(new Rect(field.x, field.y + 2, 38, field.height - 4),
                QualitySettings.activeColorSpace == ColorSpace.Linear ? air.gamma : air);
            field.xMin += 44;
            int moon = Mathf.RoundToInt(100 * MoonWeight);
            EditorGUI.LabelField(field, $"日光 {100 - moon}%   月光 {moon}%");

            Color tint = CurrentSkyTint;
            if (locked)
            {
                EditorGUILayout.LabelField("散射浓度", CurrentDensity.ToString("0.000"));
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
                float density = EditorGUILayout.Slider("散射浓度", CurrentDensity, 0, 1);
                Color color = EditorGUILayout.ColorField(EnvironmentLabel, tint, true, false, false);
                color.a = EditorGUILayout.Slider("环境色强度", tint.a, 0, 1);
                if (EditorGUI.EndChangeCheck()) SetAtmosphere(density, color);
            }
            if (cycling) EditorGUILayout.LabelField(locked ? "选择时刻可暂停并调整该时刻的参数" : "调整仅在当前窗口有效，前后时段会平滑过渡", EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
        }

        private bool showDayKeys;
        private static readonly GUIContent DifferenceColumn = new GUIContent("差异", "该时刻的天气差异强度，实际混合比例还会乘以区域权重");
        private static readonly GUIContent[] KeyColumns =
        {
            new GUIContent("时刻", "点击时间暂停并预览该时刻"),
            new GUIContent("方位", "方位角按每小时 15° 沿轨道计算"),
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
            for (int i = 0; i < dayKeys.Length; i++)
            {
                row = EditorGUILayout.GetControlRect();
                var key = dayKeys[i];
                Sky light = key.light;
                if (overcast)
                {
                    CloudKey cloud = weather.keys[i];
                    light = new Sky(light.altitude, cloud.direct, cloud.density, cloud.contrast, cloud.tint);
                }
                if (i == selected) EditorGUI.DrawRect(row, new Color(.25f, .56f, .9f, .24f));
                if (GUI.Button(Cell(0), AtmosphereTimes[i + 1], EditorStyles.miniButton)) Seek(key.hour);
                GUI.Label(Cell(1), $"{Azimuth(key.hour):0.#}°", EditorStyles.centeredGreyMiniLabel);
                GUI.Label(Cell(2), $"{light.altitude:0.#}°", EditorStyles.centeredGreyMiniLabel);
                GUI.Label(Cell(3), light.direct.ToString("0.00"), EditorStyles.centeredGreyMiniLabel);
                GUI.Label(Cell(4), light.contrast.ToString("0.00"), EditorStyles.centeredGreyMiniLabel);
                GUI.Label(Cell(5), light.density.ToString("0.00"), EditorStyles.centeredGreyMiniLabel);
                if (overcast)
                    GUI.Label(Cell(6), $"{DifferenceAt(key.hour) * 100:0}%", EditorStyles.centeredGreyMiniLabel);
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
            else if (!followDayContrast)
                EditorGUILayout.LabelField($"对比度已手动固定为 {contrast:0.00}，表中显示预设值。", EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
        }

        private void DrawLightingMode()
        {
            bool cycle = GUILayout.Toolbar(cycling ? 1 : 0, LightingModes) == 1;
            if (cycle != cycling)
            {
                cycling = playing = cycle;
                lastTick = EditorApplication.timeSinceStartup;
                SetHour(hour);
                SceneView.RepaintAll();
            }
            if (!cycling)
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("晨雾")) SetSun(65, 21, .72f);
                if (GUILayout.Button("正午")) SetSun(170, 82, .14f);
                if (GUILayout.Button("斜阳")) SetSun(310, 32, .48f);
                EditorGUILayout.EndHorizontal();
                direction = EditorGUILayout.Slider("太阳方位角", direction, 0, 360);
                elevation = EditorGUILayout.Slider("太阳高度角", elevation, 15, 90);
                return;
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(playing ? "暂停" : "播放", GUILayout.Width(56)))
            {
                playing = !playing;
                lastTick = EditorApplication.timeSinceStartup;
            }
            int minutes = Mathf.Min(1439, Mathf.FloorToInt(hour * 60 + .0001f));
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

        [SerializeField] private AnimationCurve dayExposure = DefaultExposure();

        private static AnimationCurve DefaultExposure() => new AnimationCurve(
            new Keyframe(0, 1), new Keyframe(8, 1),
            new Keyframe(10, 1.05f, .055f, .055f), new Keyframe(12, 1.17f),
            new Keyframe(14, 1.05f, -.055f, -.055f), new Keyframe(15, 1.01f, -.02f, -.02f),
            new Keyframe(16, 1), new Keyframe(24, 1));

        private float DayExposure => cycling && dayExposure != null && dayExposure.length > 0
            ? Mathf.Clamp(dayExposure.Evaluate(hour), 0, 2) : 1;

        private void DrawExposure()
        {
            if (dayExposure == null || dayExposure.length == 0) dayExposure = DefaultExposure();
            float midnight = dayExposure.Evaluate(0);
            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            dayExposure = EditorGUILayout.CurveField("昼夜曝光倍率", dayExposure, Color.yellow, new Rect(0, 0, 24, 2));
            if (EditorGUI.EndChangeCheck() && dayExposure != null && dayExposure.length > 0)
            {
                float first = dayExposure.Evaluate(0);
                SetMidnightKey(dayExposure, 0, first == midnight ? dayExposure.Evaluate(24) : first);
                SetMidnightKey(dayExposure, 24, dayExposure.Evaluate(0));
            }
            if (GUILayout.Button("还原", GUILayout.Width(46))) dayExposure = DefaultExposure();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField($"当前曝光 {DayExposure:0.00}×   横轴 0–24 时，1× 保持原亮度", EditorStyles.miniLabel);
        }

        private void DrawDaySettings()
        {
            EditorGUILayout.LabelField("昼夜循环", EditorStyles.boldLabel);
            daySeconds = EditorGUILayout.IntSlider("每昼夜（秒）", daySeconds, 10, 600);
            DrawExposure();
            EditorGUILayout.LabelField($"方位角 {CurrentDirection:0.#}°   高度角 {CurrentElevation:0.#}°   晴天直射倍率 {sky.direct:0.00}");
            EditorGUILayout.LabelField($"晴天投影 {strength * sky.direct:0.00} → {Mathf.Min(strength, farStrength) * sky.direct:0.00}   亮部染色 {lightTint * sky.direct:0.00}   预设对比度 {sky.contrast:0.00}");
        }
    }
}

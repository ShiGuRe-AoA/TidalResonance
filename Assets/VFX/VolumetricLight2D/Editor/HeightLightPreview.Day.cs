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
        private float CurrentDirection => cycling ? hour * 15 : direction;
        private float CurrentElevation => cycling ? sky.altitude : elevation;
        private Sky sky;

        private static readonly (float hour, Sky light)[] DayKeys =
        {
            ( 0, new Sky(46, .42f, .06f, .20f, new Color32(13, 24, 94, 216))),
            ( 5, new Sky(16, .15f, .12f, .22f, new Color32(42, 47, 135, 177))),
            ( 6, new Sky(15, .65f, .36f, .25f, new Color32(244, 164, 161, 57))),
            ( 8, new Sky(34, .95f, .47f, .45f, new Color32(255, 206, 146, 20))),
            (12, new Sky(82, 1,    .14f, .70f, new Color32(255, 244, 211, 0))),
            (16, new Sky(34, 1,    .32f, .55f, new Color32(255, 186, 93, 25))),
            (18, new Sky(15, .82f, .23f, .65f, new Color32(212, 81, 44, 94))),
            (19.5f, new Sky(19, .19f, .13f, .32f, new Color32(68, 44, 126, 181))),
            (22, new Sky(38, .38f, .07f, .22f, new Color32(22, 30, 103, 207)))
        };

        private void SetHour(float time)
        {
            hour = Mathf.Repeat(time, 24);
            int i = 0;
            while (i + 1 < DayKeys.Length && hour >= DayKeys[i + 1].hour) i++;
            var a = DayKeys[i];
            var b = DayKeys[(i + 1) % DayKeys.Length];
            float t = Mathf.SmoothStep(0, 1, (hour - a.hour) / ((b.hour == 0 ? 24 : b.hour) - a.hour));
            sky = new Sky(Mathf.Lerp(a.light.altitude, b.light.altitude, t),
                Mathf.Lerp(a.light.direct, b.light.direct, t),
                Mathf.Lerp(a.light.density, b.light.density, t),
                Mathf.Lerp(a.light.contrast, b.light.contrast, t), Color.Lerp(a.light.tint, b.light.tint, t));
        }

        private void TickDay()
        {
            if (!cycling || !playing) return;
            double now = EditorApplication.timeSinceStartup;
            double elapsed = now - lastTick;
            if (elapsed < 1.0 / 30) return;
            lastTick = now;
            if (!enabledPreview) return;
            SetHour(hour + (float)(elapsed * 24 / daySeconds));
            Repaint();
            if (view != 4) SceneView.RepaintAll();
        }

        private void Seek(float time)
        {
            playing = false;
            SetHour(time);
            SceneView.RepaintAll();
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
            daySeconds = EditorGUILayout.IntSlider("每昼夜（秒）", daySeconds, 10, 600);
            EditorGUILayout.LabelField($"方位角 {CurrentDirection:0}°   高度角 {CurrentElevation:0}°   空气散射 {sky.density:0.00}");
        }
    }
}

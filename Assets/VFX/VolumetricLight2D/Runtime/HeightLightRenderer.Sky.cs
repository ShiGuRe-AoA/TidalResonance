using System.Collections.Generic;
using UnityEngine;
using static TidalResonance.VFX.HeightLightSettings;

namespace TidalResonance.VFX
{
    internal sealed partial class HeightLightRenderer
    {
        internal float hour = 8;
        private float dayDirection;
        internal float CurrentDirection => settings.cycling ? dayDirection : settings.direction;
        internal float CurrentElevation => settings.cycling ? sky.altitude : settings.elevation;
        internal Sky sky;

        internal float CurrentDensity => settings.cycling ? sky.density : settings.fog;
        internal Color CurrentSkyTint => settings.cycling ? sky.tint : settings.manualTint;
        internal static float MoonAt(float time) => Mathf.SmoothStep(0, 1, (Mathf.Abs(time - 12) - 6) / 1.5f);
        internal float MoonWeight => settings.cycling ? MoonAt(hour) : 0;

        // Screen-space inclination from the right horizon. The sprite height
        // already contributes one vertical unit per unit of sampled height.
        internal float ShaftAngle => Mathf.Lerp(15, 165, (hour - 6) / 12);
        internal Vector2 DayShaftSlope => new Vector2(Mathf.Tan((90 - ShaftAngle) * Mathf.Deg2Rad), 0);

        internal AnimationCurve ShaftCurve
        {
            get
            {
                if (settings.shaftVisibility == null || settings.shaftVisibility.length == 0)
                    settings.shaftVisibility = DefaultShaftVisibility();
                return settings.shaftVisibility;
            }
        }

        internal float ShaftVisibility => settings.cycling ? Mathf.Clamp01(ShaftCurve.Evaluate(Mathf.Clamp(hour, 6, 18))) : 1;

        // These are project-space values, shared by the shader and the display swatch.
        internal Color AirColor
        {
            get
            {
                Color sun = Color.Lerp(new Color(1, .59f, .24f), new Color(1, .95f, .81f), CurrentElevation / 90);
                return Color.Lerp(sun, new Color(.39f, .57f, 1), MoonWeight);
            }
        }

        private int DayInterval(float time, out float t, out float progress)
        {
            int i = 0;
            while (i + 1 < settings.dayKeys.Length && time >= settings.dayKeys[i + 1].hour) i++;
            float end = i + 1 < settings.dayKeys.Length ? settings.dayKeys[i + 1].hour : 24;
            progress = Mathf.InverseLerp(settings.dayKeys[i].hour, end, time);
            t = Mathf.SmoothStep(0, 1, progress);
            return i;
        }

        internal void SetHour(float time)
        {
            hour = Mathf.Repeat(time, 24);
            settings.EnsureOrbit();
            int i = DayInterval(hour, out float t, out float progress);
            var a = settings.dayKeys[i];
            int next = (i + 1) % settings.dayKeys.Length;
            var b = settings.dayKeys[next];
            var start = settings.orbit[i];
            var end = settings.orbit[next];
            dayDirection = Mathf.Repeat(Mathf.LerpAngle(start.azimuth, end.azimuth,
                start.azimuthEase.Evaluate(progress)), 360);
            float altitude = Mathf.Clamp(Mathf.Lerp(start.altitude, end.altitude,
                start.altitudeEase.Evaluate(progress)), 15, 90);
            sky = new Sky(altitude,
                Mathf.Lerp(a.light.direct, b.light.direct, t),
                Mathf.Lerp(a.light.density, b.light.density, t),
                Mathf.Lerp(a.light.contrast, b.light.contrast, t), Color.Lerp(a.light.tint, b.light.tint, t));
        }

        internal float DayExposure => settings.cycling && settings.dayExposure != null && settings.dayExposure.length > 0
            ? Mathf.Clamp(settings.dayExposure.Evaluate(hour), 0, 2) : 1;

        private RenderTexture weatherMap;
        private Rect weatherBounds;
        internal bool weatherDirty = true;
        private readonly List<int> zoneOrder = new List<int>();

        internal static float CornerRadius(Zone z) => .5f * Mathf.Min(z.size.x, z.size.y) * Mathf.Clamp01(z.roundness);
        internal static float FadeWidth(Zone z) => Mathf.Min(z.fade, .5f * Mathf.Min(z.size.x, z.size.y));

        // R = overcast weight. Newer zones win ties. Neither light changes nor
        // time scrubbing invalidate the camera's world-space coverage map.
        internal void BindWeatherMap(Rect bounds, int w, int h)
        {
            if (!settings.weather.enabled)
            {
                material.SetTexture("_WeatherMap", Texture2D.blackTexture);
                return;
            }
            if (!weatherMap || weatherMap.width != w || weatherMap.height != h)
            {
                VfxResources.Release(weatherMap);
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
                for (int i = 0; i < settings.weather.zones.Count; i++)
                {
                    var z = settings.weather.zones[i];
                    if (z.enabled && bounds.Overlaps(new Rect(z.center - z.size * .5f, z.size))) zoneOrder.Add(i);
                }
                zoneOrder.Sort((a, b) =>
                {
                    int cmp = settings.weather.zones[a].priority.CompareTo(settings.weather.zones[b].priority);
                    return cmp != 0 ? cmp : a.CompareTo(b);
                });
                var old = RenderTexture.active;
                try
                {
                    RenderTexture.active = weatherMap;
                    GL.Clear(false, true, settings.weather.background == 1 ? Color.white : Color.black);
                    material.SetVector("_WeatherBounds", new Vector4(bounds.x, bounds.y, bounds.width, bounds.height));
                    foreach (int i in zoneOrder)
                    {
                        var z = settings.weather.zones[i];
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

        internal Sky CloudySky()
        {
            if (!settings.cycling)
            {
                var k = settings.weather.manual;
                return new Sky(settings.elevation, k.direct, k.density, k.contrast, k.tint);
            }
            int i = DayInterval(hour, out float t, out _);
            var a = settings.weather.keys[i];
            var b = settings.weather.keys[(i + 1) % settings.weather.keys.Length];
            float density = Mathf.Lerp(a.density, b.density, t);
            return new Sky(CurrentElevation, Mathf.Lerp(a.direct, b.direct, t),
                density,
                Mathf.Lerp(a.contrast, b.contrast, t),
                Color.Lerp(a.tint, b.tint, t));
        }

        internal static Color AmbientGain(Color tint) => Color.Lerp(Color.white,
            QualitySettings.activeColorSpace == ColorSpace.Linear ? tint.linear : tint, tint.a);

        internal static AnimationCurve DefaultDifference() => new AnimationCurve(
            new Keyframe(0, .15f), new Keyframe(5, .15f), new Keyframe(8, 1),
            new Keyframe(16, 1), new Keyframe(20, .15f), new Keyframe(24, .15f));

        // Old scene preferences predate the curve. Also handle an emptied curve.
        internal AnimationCurve DifferenceCurve
        {
            get
            {
                if (settings.weather.difference == null || settings.weather.difference.length == 0)
                    settings.weather.difference = DefaultDifference();
                return settings.weather.difference;
            }
        }

        internal float DifferenceAt(float time) => Mathf.Clamp01(DifferenceCurve.Evaluate(time));
        internal float WeatherDifference => settings.cycling ? DifferenceAt(hour) : 1f;

        internal void BindSurge(Material sea)
        {
            sea.SetTexture("_Receivers", surfaces);
            sea.SetFloat("_HeightScale", Mathf.Max(.01f, settings.heightScale));
            if (!BindColorVolume(sea)) sea.SetVector("_GradeParams", Vector4.zero);
            sea.SetFloat("_DayExposure", DayExposure);
            sea.SetVector("_ClearGain", AmbientGain(CurrentSkyTint));
            sea.SetVector("_RainGain", AmbientGain(CloudySky().tint));
            sea.SetTexture("_WeatherMap", settings.weather.enabled && weatherMap ? (Texture)weatherMap : Texture2D.blackTexture);
            sea.SetFloat("_WeatherDifference", WeatherDifference);
        }

        internal void BindOvercast(Sky cloudy)
        {
            material.SetFloat("_WeatherDifference", WeatherDifference);
            material.SetVector("_CloudGain", AmbientGain(cloudy.tint));
            material.SetVector("_CloudLight", new Vector4(settings.strength * cloudy.direct, cloudy.density,
                settings.lightTint * cloudy.direct, cloudy.contrast * cloudy.direct));
            material.SetVector("_CloudFill", new Vector4(settings.weather.ambient, settings.weather.fill, settings.softness, settings.weather.softness));
            material.SetVector("_Penumbra", new Vector4(settings.contactSoftness, settings.weather.contactSoftness,
                settings.softDistance, settings.weather.softDistance));
            Color scatter = QualitySettings.activeColorSpace == ColorSpace.Linear ? settings.weather.scatter.linear : settings.weather.scatter;
            material.SetVector("_CloudAir", Color.Lerp(scatter, new Color(.39f, .57f, 1), MoonWeight));
        }
    }
}

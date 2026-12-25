using System;
using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.VFX
{
    public sealed class HeightLightProfile : ScriptableObject
    {
        [SerializeField, HideInInspector] internal HeightLightSettings settings = new HeightLightSettings();
        [SerializeField, HideInInspector] internal Texture3D[] volumes;
    }

    // Only authored values belong in the asset. Camera caches and playback time stay per instance.
    [Serializable]
    internal sealed class HeightLightSettings
    {
        internal static readonly Color DefaultShadow = new Color32(0x59, 0x65, 0x87, 255);
        internal static readonly Color DefaultGlobal = new Color32(0xda, 0x93, 0x83, 255);
        internal const float DefaultGlobalStrength = .05f;
        internal const float MaxGlobalStrength = .1f;
        internal static readonly Color DefaultLight = new Color32(0xff, 0xe6, 0x9b, 255);

        public float direction = 310, elevation = 32, strength = .62f, softness = .5f, fog = .48f;
        public float farStrength = .32f;
        public int grassHeight = 6;
        public int grassWidth = 2;
        public bool grassTips = true;
        internal const float DefaultSoftDistance = 2f;
        public float contactSoftness, softDistance = DefaultSoftDistance;
        public bool cloudRays;
        public bool prefilterShafts = true;
        public float cloudCover = .46f, cloudSpeed = .32f, rayStrength = 1.35f;
        // Retain the serialized single-scale field as the upper bound. Old profiles
        // have no minimum, so they keep their exact fixed scale on load.
        public float cloudScale = .75f;
        public float minCloudScale;
        internal float CloudMax => Mathf.Clamp(cloudScale, .25f, 4f);
        internal float CloudMin => minCloudScale > 0 ? Mathf.Clamp(minCloudScale, .25f, CloudMax) : CloudMax;
        public float raySoftness = .25f, groundRaySoftness = .75f;
        public float clearScatter = .12f, fogBoost = 1.45f;
        public float fogExtinction = .55f;
        public float ambient = .35f, skyFill = .15f;
        public Color shadowColor = DefaultShadow, lightColor = DefaultLight;
        public Color globalColor = DefaultGlobal;
        public float globalStrength = DefaultGlobalStrength;
        public bool preserveInk = true;
        public float gradientBlend, contrast;
        public bool followDayContrast = true;
        public float low = .35f, high = .7f, transition = .2f, lightTint = .17f;
        public float heightScale = 1, ridge = .3f, thickness = .85f;
        public int quality = 1;
        public bool hierarchicalShadows = true;
        public bool hierarchicalAir = true;

        public float buildingDetail = .45f;
        public bool cycling;
        public Color manualTint = Color.clear;
        public AnimationCurve shaftVisibility = DefaultShaftVisibility();
        public AnimationCurve dayExposure = DefaultExposure();
        internal static AnimationCurve DefaultExposure() => new AnimationCurve(
            new Keyframe(0, 1), new Keyframe(8, 1),
            new Keyframe(10, 1.05f, .055f, .055f), new Keyframe(12, 1.17f),
            new Keyframe(14, 1.05f, -.055f, -.055f), new Keyframe(15, 1.01f, -.02f, -.02f),
            new Keyframe(16, 1), new Keyframe(24, 1));

        internal static AnimationCurve DefaultShaftVisibility()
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

        [Serializable]
        internal struct Sky
        {
            public float altitude, direct, density, contrast;
            public Color tint;

            public Sky(float altitude, float direct, float density, float contrast, Color tint)
            {
                this.altitude = altitude;
                this.direct = direct;
                this.density = density;
                this.contrast = contrast;
                this.tint = tint;
            }
        }


        [Serializable]
        internal struct ColorMatch
        {
            public Color source, target;
            public float radius;
            public bool automatic;
        }

        public float colorVolumeStrength = 1;

        [Serializable]
        internal struct DayKey
        {
            public float hour;
            public Sky light;
            public ColorMatch[] matches;

            internal DayKey(float hour, Sky light)
            {
                this.hour = hour;
                this.light = light;
                matches = null;
            }
        }

        internal static readonly DayKey[] DefaultDayKeys =
        {
            new DayKey( 0, new Sky(46, .42f, .04f, .20f, new Color32(16, 16, 112, 250))),
            new DayKey( 5, new Sky(16, .15f, .06f, .22f, new Color32(37, 36, 133, 229))),
            new DayKey( 6, new Sky(15, .65f, .36f, .25f, new Color32(244, 164, 161, 57))),
            new DayKey( 8, new Sky(34, .95f, .47f, .45f, new Color32(255, 206, 146, 20))),
            new DayKey(12, new Sky(82, 1,    .14f, .70f, new Color32(255, 244, 211, 0))),
            new DayKey(16, new Sky(34, 1,    .32f, .55f, new Color32(255, 186, 93, 25))),
            new DayKey(18, new Sky(15, .82f, .23f, .65f, new Color32(212, 81, 44, 94))),
            new DayKey(19.5f, new Sky(19, .19f, .09f, .32f, new Color32(68, 44, 126, 202))),
            new DayKey(22, new Sky(38, .38f, .05f, .22f, new Color32(22, 25, 116, 246)))
        };

        public DayKey[] dayKeys = (DayKey[])DefaultDayKeys.Clone();

        // Each key owns the easing to the next fixed time, including the midnight wrap.
        [Serializable]
        internal sealed class OrbitKey
        {
            public float azimuth, altitude;
            public AnimationCurve azimuthEase = AnimationCurve.Linear(0, 0, 1, 1);
            public AnimationCurve altitudeEase = AnimationCurve.EaseInOut(0, 0, 1, 1);
        }

        public OrbitKey[] orbit;

        internal void EnsureOrbit()
        {
            if (orbit != null && orbit.Length == dayKeys.Length) return;
            orbit = new OrbitKey[dayKeys.Length];
            for (int i = 0; i < orbit.Length; i++)
                orbit[i] = new OrbitKey { azimuth = dayKeys[i].hour * 15, altitude = dayKeys[i].light.altitude };
        }

        [Serializable]
        internal sealed class Zone
        {
            public string name;
            public bool enabled = true;
            public int weather, priority;
            public Vector2 center, size;
            public float fade;
            public float roundness = .85f, irregularity = .35f;
        }

        [Serializable]
        internal sealed class CloudKey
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
        internal sealed class WeatherLayout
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

        public WeatherLayout weather = new WeatherLayout();
    }
}

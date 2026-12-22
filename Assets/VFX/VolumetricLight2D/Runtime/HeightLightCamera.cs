using TidalResonance.Characters;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;

namespace TidalResonance.VFX
{
    [DisallowMultipleComponent, RequireComponent(typeof(Camera))]
    [AddComponentMenu("Tidal Resonance/Height Light Camera")]
    public sealed class HeightLightCamera : MonoBehaviour
    {
        [Tooltip("留空时使用默认昼夜、投影、散射和云隙光。配置中的手动调光模式会固定太阳方向。")]
        [SerializeField] private HeightLightProfile lightingProfile;
        [Tooltip("留空时不生成局部雾。受控角色进入雾区后起雾。")]
        [SerializeField] private FogRegionProfile fogProfile;
#if UNITY_EDITOR
        internal HeightLightProfile LightingProfile => lightingProfile;
#endif

        internal Material Surge { get; set; }
        internal HeightLightRenderer.SurgeZoom SurgeZoom { get; set; }
        internal HeightLightRenderer WaterGeometry => isActiveAndEnabled && !reload ? lighting : null;
        private static readonly int FloodSource = Shader.PropertyToID("_FloodSource");
        private HeightLightRenderer lighting;
        private MapCoverage coverage;
        private FogWorld fog;
        private FogMap fogMap;
        private int dayRevision = -1;
        private int lastFrame = -1;
        private bool reload;
        private static readonly ProfilerMarker AdvanceMarker = new ProfilerMarker("HeightLight.ClockAndFog");
        private static readonly ProfilerMarker CompositeMarker = new ProfilerMarker("HeightLight.Composite");

        private void OnEnable()
        {
            SceneManager.sceneLoaded += SceneLoaded;
            SceneManager.sceneUnloaded += SceneUnloaded;
            Tilemap.tilemapTileChanged += TilesChanged;
        }

        private void OnDisable()
        {
            SceneManager.sceneLoaded -= SceneLoaded;
            SceneManager.sceneUnloaded -= SceneUnloaded;
            Tilemap.tilemapTileChanged -= TilesChanged;
            Release();
        }

        private void OnValidate() { fogMap = null; reload = true; }
        private void SceneLoaded(Scene scene, LoadSceneMode mode) => RefreshScene();
        private void SceneUnloaded(Scene scene) => RefreshScene();
        private void TilesChanged(Tilemap map, Tilemap.SyncTile[] changes) => RefreshScene();

        // Use after spawning new casters or changing the set of visible maps.
        public void RefreshScene()
        {
            coverage?.Invalidate();
            if (lighting != null) lighting.dirty = true;
        }

        public void SetProfiles(HeightLightProfile light, FogRegionProfile region)
        {
            lightingProfile = light;
            fogProfile = region;
            fogMap = null;
            reload = true;
        }

        private void Release()
        {
            lighting?.Dispose();
            fog?.Dispose();
            coverage?.Dispose();
            lighting = null;
            fog = null;
            coverage = null;

            lastFrame = -1;
        }

        private void Prepare(Camera camera, Shader lightShader, Shader fogShader, Sprite[] buildings)
        {
            Release();
            reload = false;
            coverage = new MapCoverage { shader = lightShader, cullingMask = camera.cullingMask };
            var settings = lightingProfile
                ? JsonUtility.FromJson<HeightLightSettings>(JsonUtility.ToJson(lightingProfile.settings))
                : new HeightLightSettings { cycling = true, cloudRays = true, minCloudScale = .25f };
            lighting = new HeightLightRenderer(settings, coverage)
            {
                densitySource = DensitySource,
                buildingSprites = buildings
            };
            if (settings.cycling && settings.colorVolumeStrength > 0 && SceneColorVolume.Supported)
                lighting.colorVolume.UseBaked(lightingProfile ? lightingProfile.volumes : null);
            if (!fogProfile) return;
            fogMap ??= fogProfile.Read();
            if (fogMap == null || !fogShader || !fogShader.isSupported)
            {
                Debug.LogWarning("雾区配置或 Shader 不可用，已跳过局部雾。", this);
                return;
            }
            fog = new FogWorld(fogMap, fogShader, coverage);
        }

        // Null restores the profile default. An empty string or 无雾 clears this category.
        public bool SetFogVariant(string category, string variant)
        {
            if (!fogProfile) return false;
            fogMap ??= fogProfile.Read();
            var type = fogMap?.categories.Find(c => c.name == category);
            if (type == null) return false;
            if (variant == null) type.preview = null;
            else if (variant == "" || variant == "无雾") type.preview = -1;
            else
            {
                int index = type.variants.FindIndex(v => v.name == variant);
                if (index < 0) return false;
                type.preview = index;
            }
            return true;
        }

        private IFogDensity DensitySource(Rect bounds) => fog?.DensitySource(bounds);

        private void Advance()
        {
            if (lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            var clock = GameClock.Instance;
            if (clock && dayRevision != clock.DayRevision)
            {
                dayRevision = clock.DayRevision;
                lighting.cloudTravel = 0;
                fog?.Step(null, 0, force: 0);
            }
            lighting.clockHour = clock ? clock.LightingHour : 8f;
            var world = clock ? clock.Events : null;
            lighting.lampsOff = world?.HasFlag("Lighting.Blackout") == true;
            lighting.lampsOn = world?.HasFlag("Lighting.LampsOn") == true;
            if (lighting.settings.cycling) lighting.SetHour(lighting.clockHour.Value);
            float dt = clock && !clock.IsRunning ? 0 : Mathf.Min(Time.deltaTime, .1f);
            lighting.cloudTravel += lighting.settings.cloudSpeed * dt;
            if (fog == null || !fogProfile) return;
            var player = PlayerCharacterCore.ActivePlayer;
            fog.Step(player ? player.Position : (Vector2?)null, dt);
        }

        internal void Render(Camera camera, Shader lightShader, Shader fogShader, Sprite[] buildings,
            CommandBuffer cmd, RenderTargetIdentifier target, RenderTextureDescriptor desc)
        {
            if (reload || lighting == null || coverage.shader != lightShader)
                Prepare(camera, lightShader, fogShader, buildings);
            if (coverage.cullingMask != camera.cullingMask)
            {
                coverage.cullingMask = camera.cullingMask;
                RefreshScene();
            }
            using (AdvanceMarker.Auto()) Advance();
            var bounds = HeightLightRenderer.VisibleBounds(camera);
            lighting.surgeZoom = Surge ? SurgeZoom : default;
            bool ready = lighting.Render(bounds, desc.width, desc.height);
            // RenderOverlay reads the fog density first. Record the visible fog before the light blend.
            using (CompositeMarker.Auto())
            {
                if (ready)
                {
                    fog?.Composite(cmd, target, desc, bounds);
                    lighting.Composite(cmd, target);
                }
                // Draw the surge last so submerged buildings cannot cast shadows onto the sea.
                if (Surge)
                {
                    if (ready) lighting.BindSurge(Surge);
                    else
                    {
                        Surge.SetVector("_GradeParams", Vector4.zero);
                        Surge.SetFloat("_DayExposure", 1);
                        Surge.SetVector("_ClearGain", Vector4.one);
                        Surge.SetVector("_RainGain", Vector4.one);
                        Surge.SetFloat("_WeatherDifference", 0);
                        Surge.SetTexture("_Receivers", Texture2D.blackTexture);
                        Surge.SetFloat("_HeightScale", 1);
                    }
                    Surge.SetVector("_Visible", new Vector4(bounds.x, bounds.y, bounds.width, bounds.height));
                    // Mirror exposed surfaces from the lit town. Only allocate during the event.
                    var copy = desc;
                    copy.depthBufferBits = 0;
                    copy.msaaSamples = 1;
                    copy.bindMS = false;
                    cmd.GetTemporaryRT(FloodSource, copy, FilterMode.Point);
                    cmd.Blit(target, FloodSource);
                    cmd.Blit(FloodSource, target, Surge, 0);
                    cmd.ReleaseTemporaryRT(FloodSource);
                }
            }
        }
    }
}

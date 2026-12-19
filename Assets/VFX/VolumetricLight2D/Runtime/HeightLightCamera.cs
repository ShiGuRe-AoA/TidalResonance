using TidalResonance.Characters;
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

        private HeightLightRenderer lighting;
        private MapCoverage coverage;
        private FogSimulation fog;
        private float progress;
        private int lastFrame = -1;
        private bool reload;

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

        private void OnValidate() => reload = true;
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
            progress = 0;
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
            if (!fogProfile) return;
            var region = fogProfile.region;
            if (region?.parts == null || region.parts.Count == 0 || region.parts.Count > FogRegion.MaxParts ||
                !fogShader || !fogShader.isSupported)
            {
                Debug.LogWarning("雾区配置或 Shader 不可用，已跳过局部雾。", this);
                return;
            }
            fog = new FogSimulation(fogShader, coverage);
        }

        private FogSimulation DensitySource(Rect bounds) =>
            progress > 0 && fog != null && fog.Covers(bounds) ? fog : null;

        private void Advance()
        {
            if (lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            var clock = GameClock.Instance;
            if (lighting.settings.cycling && clock) lighting.SetHour((float)(clock.Seconds / 3600.0));
            float dt = clock && clock.Paused ? 0 : Mathf.Min(Time.deltaTime, .1f);
            lighting.cloudTravel += lighting.settings.cloudSpeed * dt;
            if (fog == null || !fogProfile) return;
            var player = PlayerCharacterCore.ActivePlayer;
            var region = fogProfile.region;
            bool inside = player && region.Contains(player.Position);
            if (!inside && progress <= 0) return;
            progress = region.Advance(progress, inside, dt);
            if (progress > 0) fog.Step(region, progress, dt);
            else fog.NeedsSeed = true;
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
            Advance();
            var bounds = HeightLightRenderer.VisibleBounds(camera);
            if (!lighting.Render(bounds, desc.width, desc.height)) return;
            // RenderOverlay reads the fog density first. Record the visible fog before the light blend.
            if (progress > 0) fog.Composite(cmd, target, desc, bounds);
            lighting.Composite(cmd, target);
        }
    }
}

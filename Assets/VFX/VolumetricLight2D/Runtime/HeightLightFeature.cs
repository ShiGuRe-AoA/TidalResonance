using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace TidalResonance.VFX
{
    [DisallowMultipleRendererFeature]
    public sealed class HeightLightFeature : ScriptableRendererFeature
    {
        [SerializeField] private Shader lightShader;
        [SerializeField] private Shader fogShader;
        [SerializeField] private Sprite[] buildingSprites;
#if UNITY_EDITOR
        internal Sprite[] BuildingSprites => buildingSprites;
#endif

        private LightPass pass;
        public override void Create() => pass = new LightPass(this);

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            Camera camera = renderingData.cameraData.camera;
            if (!Application.isPlaying || camera.cameraType != CameraType.Game || !camera.orthographic ||
                !camera.TryGetComponent(out HeightLightCamera effect) || !effect.isActiveAndEnabled ||
                !lightShader || !lightShader.isSupported) return;

            renderer.EnqueuePass(pass);
        }

        private sealed class LightPass : ScriptableRenderPass
        {
            private readonly HeightLightFeature feature;

            internal LightPass(HeightLightFeature feature)
            {
                this.feature = feature;
                profilingSampler = new ProfilingSampler("Tidal 2D Lighting and Fog");
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                // Force an intermediate color target even with HDR and post processing disabled.
                ConfigureInput(ScriptableRenderPassInput.Color);
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                ref var data = ref renderingData.cameraData;
                if (!data.camera.TryGetComponent(out HeightLightCamera effect) || !effect.isActiveAndEnabled) return;
                var cmd = CommandBufferPool.Get("Tidal 2D lighting and fog");
                try
                {
                    effect.Render(data.camera, feature.lightShader, feature.fogShader, feature.buildingSprites,
                        cmd, data.renderer.cameraColorTargetHandle.nameID, data.cameraTargetDescriptor);
                    context.ExecuteCommandBuffer(cmd);
                }
                finally { CommandBufferPool.Release(cmd); }
            }
        }
    }
}

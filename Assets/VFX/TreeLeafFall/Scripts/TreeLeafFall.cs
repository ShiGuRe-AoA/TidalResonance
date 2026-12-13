using UnityEngine;

namespace TidalResonance.Environment
{
    [DisallowMultipleComponent]
    public sealed class TreeLeafFall : MonoBehaviour
    {
        [SerializeField] private Material leafMaterial = null;
        [SerializeField] private bool emitOnEnable = true;
        [SerializeField] private Vector2 canopySize = new Vector2(0.8f, 0.25f);
        [SerializeField, Min(0f)] private float leavesPerSecond = 1.4f;
        [SerializeField, Min(1)] private int gustLeafCount = 6;
        [SerializeField, Min(1)] private int maxLeaves = 32;
        [SerializeField] private Vector2 leafSize = new Vector2(0.088f, 0.176f);
        [SerializeField] private Vector2 lifetime = new Vector2(1.6f, 3.2f);
        [SerializeField, Min(0.01f)] private float fallSpeed = 0.36f;
        [SerializeField] private float horizontalDrift = 0.11f;
        [SerializeField] private Color colorA = new Color32(111, 148, 53, 255);
        [SerializeField] private Color colorB = new Color32(185, 194, 76, 255);
        [SerializeField] private string sortingLayerName = "World";
        [SerializeField] private int sortingOrder = 5;

        private ParticleSystem particles;

        private void Awake()
        {
            if (leafMaterial == null)
            {
                Debug.LogWarning("TreeLeafFall requires a leaf material.", this);
                enabled = false;
                return;
            }

            // Configure the emitter while inactive so default particles never render.
            var emitter = new GameObject("Leaf Particles");
            emitter.SetActive(false);
            emitter.transform.SetParent(transform, false);
            emitter.layer = gameObject.layer;
            particles = emitter.AddComponent<ParticleSystem>();
            ConfigureParticles();
            emitter.SetActive(true);
        }

        private void OnEnable()
        {
            SetEmitting(emitOnEnable);
        }

        private void OnDisable()
        {
            if (particles != null)
                particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        private void OnDestroy()
        {
            if (particles != null)
                Destroy(particles.gameObject);
        }

        /// <summary>Changes ambient emission while allowing existing leaves to finish falling.</summary>
        public void SetEmitting(bool enabled)
        {
            if (particles == null || !isActiveAndEnabled)
                return;

            var emission = particles.emission;
            emission.enabled = enabled;
            if (enabled && !particles.isPlaying)
                particles.Play(false);
        }

        /// <summary>Emits extra leaves without enabling ambient emission.</summary>
        public void EmitGust()
        {
            if (particles == null || !isActiveAndEnabled)
                return;

            if (!particles.isPlaying)
                particles.Play(false);

            particles.Emit(gustLeafCount);
        }

        private void ConfigureParticles()
        {
            var main = particles.main;
            main.loop = true;
            main.playOnAwake = false;
            main.startLifetime = Range(lifetime, 0.05f);
            main.startSpeed = 0f;
            main.startSize = Range(leafSize, 0.001f);
            main.startRotation = new ParticleSystem.MinMaxCurve(-Mathf.PI, Mathf.PI);
            main.startColor = new ParticleSystem.MinMaxGradient(colorA, colorB);
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Shape;
            main.cullingMode = ParticleSystemCullingMode.Pause;
            main.maxParticles = maxLeaves;

            var emission = particles.emission;
            emission.enabled = false;
            emission.rateOverTime = leavesPerSecond;

            var shape = particles.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(Mathf.Max(0.001f, canopySize.x), Mathf.Max(0.001f, canopySize.y), 0f);

            var velocity = particles.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.x = new ParticleSystem.MinMaxCurve(horizontalDrift - 0.07f, horizontalDrift + 0.07f);
            velocity.y = new ParticleSystem.MinMaxCurve(-fallSpeed * 1.2f, -fallSpeed * 0.8f);
            velocity.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            var noise = particles.noise;
            noise.enabled = true;
            noise.separateAxes = true;
            noise.strengthX = 0.13f;
            noise.strengthY = 0.025f;
            noise.strengthZ = 0f;
            noise.frequency = 0.55f;
            noise.quality = ParticleSystemNoiseQuality.Low;

            var rotation = particles.rotationOverLifetime;
            rotation.enabled = true;
            rotation.z = new ParticleSystem.MinMaxCurve(-1.6f, 1.6f);

            var color = particles.colorOverLifetime;
            color.enabled = true;
            var fade = new Gradient();
            fade.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.12f),
                    new GradientAlphaKey(1f, 0.7f), new GradientAlphaKey(0f, 1f) });
            color.color = fade;

            var renderer = particles.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.alignment = ParticleSystemRenderSpace.View;
            renderer.sharedMaterial = leafMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.sortingLayerName = sortingLayerName;
            renderer.sortingOrder = sortingOrder;
        }

        private static ParticleSystem.MinMaxCurve Range(Vector2 values, float minimum)
        {
            return new ParticleSystem.MinMaxCurve(
                Mathf.Max(minimum, Mathf.Min(values.x, values.y)),
                Mathf.Max(minimum, Mathf.Max(values.x, values.y)));
        }
    }
}

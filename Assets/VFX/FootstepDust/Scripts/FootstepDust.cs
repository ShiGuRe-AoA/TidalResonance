using UnityEngine;

namespace TidalResonance.Vfx
{
    [DisallowMultipleComponent]
    public sealed class FootstepDust : MonoBehaviour
    {
        [SerializeField] private ParticleSystem particles = null;
        [SerializeField, Min(0.05f)] private float stepDistance = 0.29f;

        private const float TeleportDistance = 0.75f;
        private const int MaxPuffsPerFrame = 3;

        private Vector2 lastPosition;
        private float distanceSincePuff;
        private float footSide = 1f;

        private void OnEnable()
        {
            if (particles != null)
            {
                // EmitPuff supplies absolute positions, so the prefab must simulate in world space.
                var main = particles.main;
                main.simulationSpace = ParticleSystemSimulationSpace.World;
            }

            lastPosition = transform.position;
            distanceSincePuff = 0f;
            footSide = 1f;
        }

        private void LateUpdate()
        {
            if (particles == null)
                return;

            Vector2 previous = lastPosition;
            lastPosition = transform.position;
            Vector2 delta = lastPosition - previous;
            float distance = delta.magnitude;
            if (distance > TeleportDistance || Time.timeScale == 0f)
            {
                distanceSincePuff = 0f;
                return;
            }

            if (distance <= 0.0001f)
                return;

            float stride = Mathf.Max(stepDistance, 0.05f);
            Vector2 direction = delta / distance;
            Vector3 emitterPosition = particles.transform.position;
            Vector2 emitterOffset = (Vector2)emitterPosition - lastPosition;
            float nextPuff = stride - distanceSincePuff;
            for (int i = 0; i < MaxPuffsPerFrame && nextPuff <= distance; i++)
            {
                Vector2 foot = previous + direction * nextPuff + emitterOffset;
                EmitPuff(new Vector3(foot.x, foot.y, emitterPosition.z), direction);
                nextPuff += stride;
            }

            distanceSincePuff = Mathf.Repeat(distanceSincePuff + distance, stride);
        }

        private void OnDisable()
        {
            if (particles != null)
                particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        private void EmitPuff(Vector3 foot, Vector2 direction)
        {
            if (!particles.isPlaying)
                particles.Play(false);

            Vector2 sideways = new Vector2(-direction.y, direction.x);
            var particle = new ParticleSystem.EmitParams
            {
                applyShapeToPosition = false,
                position = foot + (Vector3)(sideways * (0.012f * footSide)),
                velocity = -direction * 0.23f + sideways * (0.10f * footSide)
            };
            particles.Emit(particle, 1);

            particle.position = foot - (Vector3)(sideways * (0.012f * footSide));
            particle.velocity = -direction * 0.13f - sideways * (0.075f * footSide);
            particles.Emit(particle, 1);
            footSide = -footSide;
        }
    }
}

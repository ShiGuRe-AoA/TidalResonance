using TidalResonance.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace TidalResonance.Characters
{
    [DisallowMultipleComponent, RequireComponent(typeof(Rigidbody2D))]
    public sealed class NpcMotor : MonoBehaviour
    {
        [SerializeField, Min(.01f)] private float speed = 2.2f;
        [SerializeField, Min(.01f)] private float maximumSpeed = 3f;
        [SerializeField] private bool allowDirectWithoutMap;
        [SerializeField] private Animator animator;
        private Rigidbody2D body;
        private NpcCharacterCore core;
        private Vector2 desiredVelocity;
        private Vector2 initialPosition;
        private NavMeshPath query;
        private Vector3[] route;
        private int corner;
        private float refresh;
        private Vector2 destination;
        private WorldMap routeMap;

        private NpcCharacterCore Core => core ? core : (core = GetComponent<NpcCharacterCore>());
        private Rigidbody2D Body => body ? body : (body = GetComponent<Rigidbody2D>());
        public Vector2 Position => Body.position;
        public Vector2 Velocity => Body.velocity;
        public Vector2 Facing { get; private set; } = Vector2.down;
        internal float ConfiguredMaxSpeed => maximumSpeed;
        public float MaxSpeed => Core ? Core.MoveSpeed : maximumSpeed;
        public float Speed => Mathf.Min(speed, MaxSpeed);

        private void Awake()
        {
            initialPosition = Body.position;
            query = new NavMeshPath();
            if (animator && Core)
            {
                var config = Core.Configuration;
                if (config) animator.runtimeAnimatorController = config.AnimationController;
            }
        }

        // The clock and the player submit commands before this single physics writer.
        private void FixedUpdate()
        {
            if (Core && Core.isActiveAndEnabled)
                Body.velocity = desiredVelocity;
        }

        private void OnDisable() => Halt();

        private bool Query(Vector2 from, Vector2 to, float tolerance, out Vector3[] corners)
        {
            corners = null;
            var map = WorldMap.Instance;
            if (!map) return allowDirectWithoutMap;
            if (!map.TryCalculatePath(from, to, query)) return false;
            corners = query.corners;
            return corners.Length > 0 && Vector2.Distance(corners[corners.Length - 1], to) <= tolerance;
        }

        public float Distance(Vector2 from, Vector2 to, float tolerance)
        {
            if (Vector2.Distance(from, to) <= tolerance) return 0;
            if (!Query(from, to, tolerance, out var points)) return float.PositiveInfinity;
            if (points == null) return Vector2.Distance(from, to);
            float length = 0;
            foreach (Vector2 p in points)
            {
                length += Vector2.Distance(from, p);
                from = p;
            }
            return length;
        }

        public bool Move(Vector2 to, float velocity, float tolerance, float dt)
        {
            if (!isActiveAndEnabled || !Core || !Core.isActiveAndEnabled || Core.IsPlayerControlled || dt <= 0)
                return false;
            if (Vector2.Distance(Position, to) <= tolerance) { Stop(); return true; }
            refresh -= dt;
            if (refresh <= 0 || destination != to || routeMap != WorldMap.Instance)
            {
                if (!Query(Position, to, tolerance, out route)) { Stop(); return false; }
                destination = to;
                routeMap = WorldMap.Instance;
                corner = 0;
                refresh = .4f;
            }
            Vector2 point = to;
            if (route != null)
            {
                while (corner < route.Length && Vector2.Distance(Position, route[corner]) < .02f) corner++;
                if (corner < route.Length) point = route[corner];
            }
            Vector2 delta = point - Position;
            SetVelocity(Vector2.ClampMagnitude(delta / dt, Mathf.Clamp(velocity, 0, MaxSpeed)));
            return true;
        }

        public void Stop()
        {
            if (!Core || !Core.IsPlayerControlled) Halt();
        }

        internal void ReturnToSpawn()
        {
            Halt();
            Body.position = initialPosition;
            Body.angularVelocity = 0;
            Facing = Vector2.down;
            if (animator && animator.runtimeAnimatorController) animator.SetInteger("Direction", 0);
        }

        internal void Halt()
        {
            refresh = 0;
            route = null;
            SetVelocity(Vector2.zero);
            if (Body) Body.velocity = Vector2.zero;
        }

        internal void SetVelocity(Vector2 velocity)
        {
            desiredVelocity = velocity;
            if (velocity.sqrMagnitude > 0f)
                Facing = velocity.normalized;
            if (!animator || !animator.runtimeAnimatorController) return;
            bool moving = velocity.sqrMagnitude > .0001f;
            animator.SetBool("Moving", moving);
            if (moving) animator.SetInteger("Direction", Mathf.Abs(velocity.x) > Mathf.Abs(velocity.y)
                ? (velocity.x < 0 ? 2 : 3) : (velocity.y > 0 ? 1 : 0));
        }
    }
}

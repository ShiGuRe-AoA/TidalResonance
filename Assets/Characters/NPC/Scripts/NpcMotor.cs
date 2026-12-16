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
        private PlayerCharacterCore player;
        private NavMeshPath query;
        private Vector3[] route;
        private int corner;
        private float refresh;
        private Vector2 destination;
        private WorldMap routeMap;

        public Vector2 Position => body.position;
        public float MaxSpeed => player ? player.MoveSpeed : maximumSpeed;
        public float Speed => Mathf.Min(speed, MaxSpeed);

        private void Awake()
        {
            body = GetComponent<Rigidbody2D>();
            player = GetComponent<PlayerCharacterCore>();
            query = new NavMeshPath();
            if (animator && !player)
            {
                var config = GetComponent<NpcCharacterCore>().Configuration;
                if (config) animator.runtimeAnimatorController = config.AnimationController;
            }
        }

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
            Drive(Vector2.ClampMagnitude(delta / dt, Mathf.Min(velocity, MaxSpeed)));
            return true;
        }

        public void Stop()
        {
            refresh = 0;
            if (body) Drive(Vector2.zero);
        }

        private void Drive(Vector2 velocity)
        {
            if (player)
            {
                if (!player.IsPlayerControlled) player.SetNpcMovement(velocity / Mathf.Max(.001f, MaxSpeed));
                return;
            }
            body.velocity = velocity;
            if (!animator || !animator.runtimeAnimatorController) return;
            bool moving = velocity.sqrMagnitude > .0001f;
            animator.SetBool("Moving", moving);
            if (moving) animator.SetInteger("Direction", Mathf.Abs(velocity.x) > Mathf.Abs(velocity.y)
                ? (velocity.x < 0 ? 2 : 3) : (velocity.y > 0 ? 1 : 0));
        }
    }
}

using UnityEngine;

namespace TidalResonance.Characters
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Animator))]
    [DefaultExecutionOrder(100)]
    public sealed class PlayerCharacterAnimator : MonoBehaviour
    {
        private enum Direction { Front, Back, Left, Right }

        private const float MinimumMoveSpeed = 0.01f;
        private static readonly int DirectionParameter = Animator.StringToHash("Direction");
        private static readonly int MovingParameter = Animator.StringToHash("Moving");

        private PlayerCharacterCore character;
        private Animator animator;

        private void Awake()
        {
            character = GetComponentInParent<PlayerCharacterCore>();
            animator = GetComponent<Animator>();
        }

        private void OnEnable()
        {
            var configuration = character != null ? character.Configuration : null;
            if (configuration != null)
                animator.runtimeAnimatorController = configuration.AnimationController;
        }

        private void Update()
        {
            if (character == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null)
                return;

            Vector2 facing = character.Facing;
            Direction direction;
            if (Mathf.Abs(facing.x) > Mathf.Abs(facing.y))
                direction = facing.x < 0f ? Direction.Left : Direction.Right;
            else
                direction = facing.y > 0f ? Direction.Back : Direction.Front;

            bool moving = character.Velocity.sqrMagnitude > MinimumMoveSpeed * MinimumMoveSpeed;
            animator.SetInteger(DirectionParameter, (int)direction);
            animator.SetBool(MovingParameter, moving);
        }
    }
}

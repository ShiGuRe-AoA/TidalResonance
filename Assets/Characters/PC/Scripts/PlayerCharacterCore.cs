using System;
using UnityEngine;

namespace TidalResonance.Characters
{
    [RequireComponent(typeof(PlayerInputController))]
    public sealed class PlayerCharacterCore : NpcCharacterCore
    {
        [SerializeField] private PlayerInputController playerInput = null;
        [SerializeField, Tooltip("局部 +Y 指向角色朝向，可挂接手电筒等随朝向旋转的物体。")]
        private Transform facingPivot;
        [SerializeField] private Transform flashlight;
        public Transform Flashlight => flashlight;
        [SerializeField] private MonoBehaviour npcDriver = null;
        [SerializeField] private bool startControlled = false;
        [SerializeField, Min(0f)] private float moveSpeed = 2.2f;

        public static PlayerCharacterCore ActivePlayer { get; private set; }
        public override bool IsPlayerControlled => ActivePlayer == this;
        public override float MoveSpeed => moveSpeed;

        public event Action<bool> ControlChanged;
        public event Action<Vector2> InteractionRequested;

        protected override void Awake()
        {
            base.Awake();
            if (!playerInput) playerInput = GetComponent<PlayerInputController>();
            if (!GetComponent<PlayerInteraction>()) gameObject.AddComponent<PlayerInteraction>();
            if (!npcDriver) npcDriver = Schedule;
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            if (!isActiveAndEnabled)
                return;

            if (startControlled && ActivePlayer == null)
                SetPlayerControlled(true);
            else
                SetDrivers(false);
        }

        private void LateUpdate()
        {
            if (!facingPivot) return;
            Vector2 direction = Facing;
            if (direction.sqrMagnitude > .0001f)
                facingPivot.rotation = Quaternion.Euler(0, 0, Vector2.SignedAngle(Vector2.up, direction));
        }

        protected override void OnDisable()
        {
            bool wasControlled = IsPlayerControlled;
            if (wasControlled)
                ActivePlayer = null;

            if (playerInput != null)
                playerInput.enabled = false;
            if (npcDriver != null)
                npcDriver.enabled = false;
            if (Schedule && Schedule != npcDriver)
                Schedule.enabled = false;
            base.OnDisable();

            if (wasControlled)
                ControlChanged?.Invoke(false);
        }

        // The cycle manager can call this on the next protagonist at each handoff.
        public void SetPlayerControlled(bool controlled)
        {
            if (!isActiveAndEnabled || controlled == IsPlayerControlled)
                return;

            if (controlled && ActivePlayer != null)
                ActivePlayer.SetPlayerControlled(false);

            ActivePlayer = controlled ? this : null;
            StopMoving();
            SetDrivers(controlled);
            ControlChanged?.Invoke(controlled);
        }

        internal void ReadPlayerMovement(Vector2 direction)
        {
            if (IsPlayerControlled)
                SetMovement(direction);
        }

        internal void RequestInteraction()
        {
            if (IsPlayerControlled)
                InteractionRequested?.Invoke(Facing);
        }

        private void SetDrivers(bool controlled)
        {
            // A custom NPC driver replaces the built-in schedule, never runs alongside it.
            if (!controlled && playerInput) playerInput.enabled = false;
            if (npcDriver != Schedule) Schedule.enabled = false;
            if (npcDriver) npcDriver.enabled = !controlled;
            if (controlled && playerInput) playerInput.enabled = true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ClearActivePlayer() => ActivePlayer = null;
    }
}

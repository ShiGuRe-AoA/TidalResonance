using System;
using UnityEngine;

namespace TidalResonance.Characters
{
    [RequireComponent(typeof(Rigidbody2D))]
    public sealed class PlayerCharacterCore : NpcCharacterCore
    {
        [SerializeField] private PlayerInputController playerInput = null;
        [SerializeField] private MonoBehaviour npcDriver = null;
        [SerializeField] private bool startControlled = false;
        [SerializeField, Min(0f)] private float moveSpeed = 2.2f;

        private Rigidbody2D body;
        private Vector2 moveDirection;

        public static PlayerCharacterCore ActivePlayer { get; private set; }
        public bool IsPlayerControlled => ActivePlayer == this;
        public Vector2 Facing { get; private set; } = Vector2.down;
        public float MoveSpeed => moveSpeed;
        public Vector2 Position => body.position;
        public Vector2 Velocity => body.velocity;

        public event Action<bool> ControlChanged;
        public event Action<Vector2> InteractionRequested;

        private void Awake()
        {
            body = GetComponent<Rigidbody2D>();
            if (!npcDriver) npcDriver = GetComponent<NpcSchedule>();
            if (playerInput == null)
                playerInput = GetComponent<PlayerInputController>();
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

        protected override void OnDisable()
        {
            bool wasControlled = IsPlayerControlled;
            if (wasControlled)
                ActivePlayer = null;

            StopMoving();
            if (playerInput != null)
                playerInput.enabled = false;
            if (npcDriver != null)
                npcDriver.enabled = false;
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

        public void SetNpcMovement(Vector2 direction)
        {
            if (isActiveAndEnabled && !IsPlayerControlled)
                SetMovement(direction);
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

        private void FixedUpdate()
        {
            body.velocity = moveDirection * moveSpeed;
        }

        private void SetMovement(Vector2 direction)
        {
            moveDirection = Vector2.ClampMagnitude(direction, 1f);
            if (moveDirection.sqrMagnitude > 0f)
                Facing = moveDirection.normalized;
        }

        private void SetDrivers(bool controlled)
        {
            if (controlled)
            {
                if (npcDriver != null)
                    npcDriver.enabled = false;
                if (playerInput != null)
                    playerInput.enabled = true;
            }
            else
            {
                if (playerInput != null)
                    playerInput.enabled = false;
                if (npcDriver != null)
                    npcDriver.enabled = true;
            }
        }

        private void StopMoving()
        {
            moveDirection = Vector2.zero;
            if (body != null)
                body.velocity = Vector2.zero;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ClearActivePlayer() => ActivePlayer = null;
    }
}

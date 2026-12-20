using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.Characters
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Rigidbody2D), typeof(NpcMotor), typeof(NpcSchedule))]
    public class NpcCharacterCore : MonoBehaviour
    {
        [SerializeField] private Character_SO configuration = null;
        private NpcSchedule schedule;
        private NpcMotor motor;
        private string registeredId;
        private readonly HashSet<WorldItem> inventory = new HashSet<WorldItem>();
        public IReadOnlyCollection<WorldItem> Inventory => inventory;
        internal void AddItem(WorldItem item) => inventory.Add(item);
        internal void RemoveItem(WorldItem item) => inventory.Remove(item);

        public Character_SO Configuration => configuration;
        public string CharacterId => configuration != null ? configuration.CharacterId : string.Empty;
        public string DisplayName => configuration != null ? configuration.DisplayName : string.Empty;

        public NpcSchedule Schedule => schedule ? schedule : (schedule = GetComponent<NpcSchedule>());
        public NpcMotor Motor => motor ? motor : (motor = GetComponent<NpcMotor>());
        public virtual bool IsPlayerControlled => false;
        public virtual float MoveSpeed => Motor.ConfiguredMaxSpeed;
        public Vector2 Position => Motor.Position;
        public Vector2 Velocity => Motor.Velocity;
        public Vector2 Facing => Motor.Facing;

        // Existing serialized instances may predate the required components.
        protected virtual void Awake()
        {
            if (!Motor) motor = gameObject.AddComponent<NpcMotor>();
            if (!Schedule) schedule = gameObject.AddComponent<NpcSchedule>();
        }

        // GameClock can be bootstrapped after the scene's OnEnable callbacks.
        protected virtual void Start() => Schedule.Bind();

        public void SetNpcMovement(Vector2 direction)
        {
            if (isActiveAndEnabled && !IsPlayerControlled)
                SetMovement(direction);
        }

        protected void SetMovement(Vector2 direction) =>
            Motor.SetVelocity(Vector2.ClampMagnitude(direction, 1f) * MoveSpeed);

        protected void StopMoving()
        {
            if (Motor) Motor.Halt();
        }

        public bool TryInteract(NpcAction action) =>
            isActiveAndEnabled && NpcInteractionTarget.TryInteract(this, action);

        public bool TryInject(NpcEvent definition, NpcEventSource source = NpcEventSource.External)
        {
            var schedule = Schedule;
            return schedule && schedule.TryInject(definition, source);
        }

        public bool TryInject(NpcEventData preset, NpcEventSource source = NpcEventSource.External) =>
            preset && TryInject(preset.definition, source);

        public static NpcCharacterCore GetCharacter(string key) =>
            CharacterRegistry.Instance.GetCharacter(key);

        public static bool TryGet(string id, out NpcCharacterCore character)
        {
            character = GetCharacter(id);
            return character != null;
        }

        protected virtual void OnEnable()
        {
            if (!CharacterRegistry.Instance.TryRegister(this))
            {
                enabled = false;
                return;
            }

            registeredId = CharacterId;
            Schedule.Bind();
        }

        protected virtual void OnDisable()
        {
            StopMoving();
            CharacterRegistry.Instance.Unregister(registeredId, this);
            registeredId = null;
        }
    }
}

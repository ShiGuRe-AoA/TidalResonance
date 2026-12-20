using UnityEngine;

namespace TidalResonance.Characters
{
    // A pickup has one physical identity. Its owner changes only on collection,
    // installation and reset. A switch can depend on a socket used by anyone.
    [RequireComponent(typeof(SpriteRenderer))]
    public sealed class WorldItem : NpcInteractionTarget
    {
        public enum Role { Pickup, Socket, Switch }
        public Role role;
        public string displayName;
        [Tooltip("插槽指定要放入的拾取物，开关可指定前置插槽。")]
        public WorldItem prerequisite;
        public Sprite activatedSprite;
        public string worldEventId;

        private SpriteRenderer visual;
        private Sprite original;
        public NpcCharacterCore Holder { get; private set; }
        public string Label => string.IsNullOrEmpty(displayName) ? targetId : displayName;

        private void Awake()
        {
            visual = GetComponent<SpriteRenderer>();
            original = visual.sprite;
        }

        private void OnValidate() => Configure();

        private void Configure()
        {
            singleUse = true;
            interaction = role == Role.Pickup ? NpcInteraction.PickUp : NpcInteraction.Operate;
        }

        protected override void OnEnable()
        {
            Configure();
            base.OnEnable();
        }

        public override bool CanUse(NpcCharacterCore actor)
        {
            if (!actor || !actor.isActiveAndEnabled || !isActiveAndEnabled || Used) return false;
            switch (role)
            {
                case Role.Pickup: return true;
                case Role.Socket: return prerequisite && prerequisite.role == Role.Pickup &&
                                         prerequisite.Holder == actor;
                case Role.Switch: return !prerequisite || prerequisite.Used;
                default: return false;
            }
        }

        public override bool Use(NpcCharacterCore actor)
        {
            if (!CanUse(actor)) return false;
            if (role == Role.Pickup)
            {
                Holder = actor;
                actor.AddItem(this);
                visual.enabled = false;
            }
            else
            {
                if (role == Role.Socket) prerequisite.Release();
                if (activatedSprite) visual.sprite = activatedSprite;
            }
            // Publish only after ownership and visual state have been committed.
            MarkUsed(actor);
            if (!string.IsNullOrWhiteSpace(worldEventId))
                NpcSchedule.PublishWorldEvent(actor, worldEventId);
            return true;
        }

        private void Release()
        {
            if (Holder) Holder.RemoveItem(this);
            Holder = null;
        }

        private void OnDestroy() => Release();

        public override void ResetUsage()
        {
            base.ResetUsage();
            Release();
            visual.enabled = true;
            visual.sprite = original;
        }

        public override string Prompt(NpcCharacterCore actor)
        {
            if (Used) return role == Role.Socket ? "已装入 · " + Label : "已启动 · " + Label;
            if (!CanUse(actor)) return prerequisite ? "需要 " + prerequisite.Label : "缺少物品配置";
            if (role == Role.Pickup) return "拾取 " + Label;
            if (role == Role.Socket) return "装入 " + prerequisite.Label;
            return "启动 " + Label;
        }
    }
}

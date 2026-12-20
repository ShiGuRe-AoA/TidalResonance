using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace TidalResonance.Characters
{
    public class NpcInteractionTarget : MonoBehaviour
    {
        public string targetId;
        public NpcInteraction interaction;
        public bool singleUse;
        public UnityEvent<NpcCharacterCore> onUsed = new UnityEvent<NpcCharacterCore>();
        public bool Used { get; private set; }
        private static readonly List<NpcInteractionTarget> Targets = new List<NpcInteractionTarget>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Clear()
        {
            Targets.Clear();
            UsedTargets.Clear();
        }

        // Keep used targets even while disabled so restarting a day resets them too.
        private static readonly HashSet<NpcInteractionTarget> UsedTargets = new HashSet<NpcInteractionTarget>();

        internal static void RestartDay()
        {
            foreach (var target in new List<NpcInteractionTarget>(UsedTargets))
                if (target) target.ResetUsage();
            UsedTargets.Clear();
        }

        public virtual string Prompt(NpcCharacterCore actor) => interaction switch
        {
            NpcInteraction.Sit => "坐下",
            NpcInteraction.PickUp => "拾取 " + targetId,
            _ => "操作 " + targetId
        };

        protected virtual void OnEnable()
        {
            if (string.IsNullOrWhiteSpace(targetId) || Targets.Exists(t => t.targetId == targetId))
            {
                Debug.LogError($"Missing or duplicate interaction ID: {targetId}", this);
                enabled = false;
                return;
            }
            Targets.Add(this);
        }

        protected virtual void OnDisable() => Targets.Remove(this);
        public virtual void ResetUsage()
        {
            Used = false;
            UsedTargets.Remove(this);
        }
        public virtual bool CanUse(NpcCharacterCore actor) => !singleUse || !Used;

        public virtual bool Use(NpcCharacterCore actor)
        {
            if (!CanUse(actor)) return false;
            MarkUsed(actor);
            return true;
        }

        protected void MarkUsed(NpcCharacterCore actor)
        {
            Used = true;
            UsedTargets.Add(this);
            onUsed.Invoke(actor);
        }

        public static bool TryInteract(NpcCharacterCore actor, NpcAction action)
        {
            var best = Find(actor, action.range, action.interaction, action.targetId);
            return best && best.Use(actor);
        }

        internal static NpcInteractionTarget Find(NpcCharacterCore actor, float range,
            NpcInteraction? kind = null, string id = null, bool hintOnly = false)
        {
            if (!actor || !actor.isActiveAndEnabled || !float.IsFinite(range) || range <= 0) return null;
            NpcInteractionTarget best = null;
            float distance = range * range;
            foreach (var target in Targets)
            {
                if ((kind.HasValue && target.interaction != kind.Value) ||
                    (!string.IsNullOrEmpty(id) && id != target.targetId)) continue;
                float d = ((Vector2)(target.transform.position - actor.transform.position)).sqrMagnitude;
                if (d > distance || (best && d == distance &&
                    string.CompareOrdinal(target.targetId, best.targetId) >= 0)) continue;
                if (hintOnly)
                {
                    if (!(target is WorldItem item) || item.role == WorldItem.Role.Pickup) continue;
                }
                else if (!target.CanUse(actor)) continue;
                distance = d;
                best = target;
            }
            return best;
        }
    }
}

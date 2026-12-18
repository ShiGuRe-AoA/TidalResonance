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
        private static void Clear() => Targets.Clear();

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
        public void ResetUsage() => Used = false;
        public virtual bool CanUse(NpcCharacterCore actor) => !singleUse || !Used;

        public virtual bool Use(NpcCharacterCore actor)
        {
            if (!CanUse(actor)) return false;
            Used = true;
            onUsed.Invoke(actor);
            return true;
        }

        public static bool TryInteract(NpcCharacterCore actor, NpcAction action)
        {
            NpcInteractionTarget best = null;
            float distance = action.range * action.range;
            foreach (var target in Targets)
            {
                if (target.interaction != action.interaction ||
                    (!string.IsNullOrEmpty(action.targetId) && action.targetId != target.targetId) ||
                    !target.CanUse(actor)) continue;
                float d = ((Vector2)(target.transform.position - actor.transform.position)).sqrMagnitude;
                if (d > distance || (best && d == distance &&
                    string.CompareOrdinal(target.targetId, best.targetId) >= 0)) continue;
                distance = d;
                best = target;
            }
            return best && best.Use(actor);
        }
    }
}

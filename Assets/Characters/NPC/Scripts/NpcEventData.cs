using System;
using UnityEngine;

namespace TidalResonance.Characters
{
    public enum NpcWait { Stand, Wander }
    public enum NpcActionKind { WorldEvent, Interact }
    public enum NpcInteraction { Sit, PickUp, Operate }
    public enum NpcEventSource { Default, External, Replay }

    [Serializable]
    public struct NpcAction
    {
        [Min(0)] public int offset;
        public NpcActionKind kind;
        [Tooltip("世界事件 ID，或指定物品 ID。交互留空时选最近可用目标。")]
        public string targetId;
        public NpcInteraction interaction;
        [Min(0)] public float range;
    }

    [Serializable]
    public sealed class NpcEvent
    {
        public string id;
        [Min(0)] public int start;
        [Min(0)] public int duration;
        public int priority;
        public Vector2 position;
        public bool relativeToSpawn;
        public NpcWait wait;
        [Min(0)] public float wanderRadius = 1;
        public NpcAction[] actions = Array.Empty<NpcAction>();
        public int End => start + duration;

        internal NpcEvent Snapshot(Vector2 origin)
        {
            if (string.IsNullOrWhiteSpace(id) || start < 0 || start > GameClock.DaySeconds ||
                duration < 0 || duration > GameClock.DaySeconds - start ||
                !float.IsFinite(position.x) || !float.IsFinite(position.y) ||
                !float.IsFinite(wanderRadius) || wanderRadius < 0) return null;
            var copy = (NpcEvent)MemberwiseClone();
            if (relativeToSpawn) copy.position += origin;
            copy.relativeToSpawn = false;
            copy.actions = actions == null ? Array.Empty<NpcAction>() : (NpcAction[])actions.Clone();
            for (int i = 0; i < copy.actions.Length; i++)
            {
                var action = copy.actions[i];
                if (action.offset < 0 || action.offset > duration ||
                    (action.kind == NpcActionKind.WorldEvent && string.IsNullOrWhiteSpace(action.targetId)) ||
                    (action.kind == NpcActionKind.Interact && (!float.IsFinite(action.range) || action.range <= 0)))
                    return null;
                // Stable insertion sort preserves authored order for simultaneous actions.
                int j = i;
                while (j > 0 && copy.actions[j - 1].offset > action.offset)
                {
                    copy.actions[j] = copy.actions[j - 1];
                    j--;
                }
                copy.actions[j] = action;
            }
            return copy;
        }
    }

    [CreateAssetMenu(menuName = "Tidal Resonance/NPC Event", fileName = "NpcEvent")]
    public sealed class NpcEventData : ScriptableObject
    {
        public NpcEvent definition = new NpcEvent();
    }
}

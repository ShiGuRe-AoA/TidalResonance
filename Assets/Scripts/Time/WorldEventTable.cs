using System;
using UnityEngine;
using TidalResonance.Characters;

namespace TidalResonance
{
    public enum WorldTrigger { Time, Signal, FlagChanged }

    [Serializable]
    public sealed class WorldRule
    {
        public string id;
        public WorldTrigger trigger;
        [Tooltip("Time 使用从零点起的秒数，例如 18:00 为 64800。")]
        [Range(0, GameClock.DaySeconds)] public int second;
        [Tooltip("Time 规则在开日时按顺序还原已到时的标记，不补发信号或日程。仅用于无条件状态。")]
        public bool initializeFlags;
        [Tooltip("Signal 的信号 ID 或 FlagChanged 的标记名。")]
        public string key;
        [Tooltip("可选。仅处理指定角色发出的信号。")]
        public string actorId;
        public bool oncePerDay = true;
        public string[] requireAll = Array.Empty<string>();
        public string[] requireNone = Array.Empty<string>();
        public string[] setFlags = Array.Empty<string>();
        public string[] clearFlags = Array.Empty<string>();
        [Tooltip("可选。给指定角色注入日程，留空时使用信号来源角色。")]
        public string npcId;
        public NpcEventData schedule;
        [Tooltip("可选。成功后发出的后续信号。")]
        public string emit;
    }

    [CreateAssetMenu(menuName = "Tidal Resonance/World Event Table")]
    public sealed class WorldEventTable : ScriptableObject
    {
        public WorldRule[] rules = Array.Empty<WorldRule>();
    }
}

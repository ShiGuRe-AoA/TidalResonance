using System;
using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance
{
    public sealed class DialogTable : ScriptableObject
    {
        [Serializable]
        public sealed class Line
        {
            public string idKey;
            public bool currentPlayer;
            public string characterId;
            public Emotion emotion;
            [TextArea(2, 8)] public string text;
            public Sprite illustration;
            [Min(0)] public float charactersPerSecond;
        }

        [SerializeField] private Line[] lines = Array.Empty<Line>();
        private Dictionary<string, Line> index;

        private void OnValidate() => index = null;

        // A null value marks a duplicate. Never silently choose between conflicting rows.
        private void BuildIndex()
        {
            index = new Dictionary<string, Line>(StringComparer.Ordinal);
            foreach (var line in lines)
            {
                if (line == null || string.IsNullOrWhiteSpace(line.idKey)) continue;
                string key = line.idKey.Trim();
                if (!index.TryAdd(key, line)) index[key] = null;
            }
        }

        public bool TryGet(string idKey, out Line line)
        {
            line = null;
            if (string.IsNullOrWhiteSpace(idKey)) return false;
            if (index == null) BuildIndex();
            return index.TryGetValue(idKey.Trim(), out line) && line != null;
        }

        internal bool Resolve(string key, string playerId, out Line line)
        {
            if (!TryGet(key, out line))
            {
                Debug.LogWarning($"对话 IDKey 为空、缺失或重复：{key}", this);
                return false;
            }
            if (!line.currentPlayer) return true;
            if (string.IsNullOrWhiteSpace(playerId))
            {
                Debug.LogWarning($"对话 {key} 需要当前主角。", this);
                return false;
            }

            // Only current-player entries opt into the optional Key.CharacterId convention.
            string variant = line.idKey.Trim() + "." + playerId;
            if (!index.TryGetValue(variant, out var specific)) return true;
            if (specific == null)
            {
                Debug.LogWarning($"对话 IDKey 重复：{variant}", this);
                return false;
            }
            line = specific;
            return true;
        }
    }
}

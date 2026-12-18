using System;
using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.Characters
{
    [DisallowMultipleComponent]
    public class NpcCharacterCore : MonoBehaviour
    {
        [SerializeField] private Character_SO configuration = null;
        private string registeredId;
        private static readonly Dictionary<string, NpcCharacterCore> Characters =
            new Dictionary<string, NpcCharacterCore>(StringComparer.Ordinal);

        public Character_SO Configuration => configuration;
        public string CharacterId => configuration != null ? configuration.CharacterId : string.Empty;
        public string DisplayName => configuration != null ? configuration.DisplayName : string.Empty;

        public NpcSchedule Schedule => GetComponent<NpcSchedule>();
        public bool TryInject(NpcEvent definition, NpcEventSource source = NpcEventSource.External)
        {
            var schedule = Schedule;
            return schedule && schedule.TryInject(definition, source);
        }

        public bool TryInject(NpcEventData preset, NpcEventSource source = NpcEventSource.External) =>
            preset && TryInject(preset.definition, source);

        public static bool TryGet(string id, out NpcCharacterCore character)
        {
            character = null;
            return !string.IsNullOrWhiteSpace(id) && Characters.TryGetValue(id, out character);
        }

        protected virtual void OnEnable()
        {
            string characterId = CharacterId;
            if (string.IsNullOrWhiteSpace(characterId))
            {
                Debug.LogError("A character needs a Character_SO configuration with a stable ID.", this);
                enabled = false;
                return;
            }

            if (Characters.TryGetValue(characterId, out var existing) && existing != this)
            {
                Debug.LogError($"Duplicate character ID: {characterId}", this);
                enabled = false;
                return;
            }

            Characters[characterId] = this;
            registeredId = characterId;
        }

        protected virtual void OnDisable()
        {
            if (registeredId != null &&
                Characters.TryGetValue(registeredId, out var registered) && registered == this)
            {
                Characters.Remove(registeredId);
            }

            registeredId = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ClearRegistry() => Characters.Clear();
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.Characters
{
    /// <summary>Live players and NPCs, keyed by Character_SO.CharacterId.</summary>
    public sealed class CharacterRegistry
    {
        public static CharacterRegistry Instance { get; } = new CharacterRegistry();

        private readonly Dictionary<string, NpcCharacterCore> characters =
            new Dictionary<string, NpcCharacterCore>(StringComparer.Ordinal);

        private CharacterRegistry() { }

        /// <summary>Returns the active character with this exact ID, or null.</summary>
        public NpcCharacterCore GetCharacter(string key)
        {
            if (string.IsNullOrWhiteSpace(key) || !characters.TryGetValue(key, out var character))
                return null;

            return character && character.isActiveAndEnabled ? character : null;
        }

        internal bool TryRegister(NpcCharacterCore character)
        {
            string key = character.CharacterId;
            if (string.IsNullOrWhiteSpace(key))
            {
                Debug.LogError("A character needs a Character_SO configuration with a stable ID.", character);
                return false;
            }

            var existing = GetCharacter(key);
            if (existing && existing != character)
            {
                Debug.LogError($"Duplicate character ID: {key}", character);
                return false;
            }

            characters[key] = character;
            return true;
        }

        internal void Unregister(string key, NpcCharacterCore character)
        {
            if (key != null && characters.TryGetValue(key, out var owner) && owner == character)
                characters.Remove(key);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRegistry() => Instance.characters.Clear();
    }
}

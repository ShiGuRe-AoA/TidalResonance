using TidalResonance.Characters;
using UnityEngine;

namespace TidalResonance
{
    // Keeps the original prefab and off-screen speakers available in player builds.
    public sealed class DialogSettings : ScriptableObject
    {
        [SerializeField] private DialogWindow windowPrefab;
        [SerializeField] private Character_SO[] characters = new Character_SO[0];

        internal DialogWindow WindowPrefab => windowPrefab;

        internal Character_SO Resolve(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            var actor = CharacterRegistry.Instance.GetCharacter(id);
            if (actor && actor.Configuration) return actor.Configuration;
            foreach (var item in characters)
                if (item && item.CharacterId == id) return item;

            Debug.LogWarning($"Unknown dialog speaker '{id}'. Showing narration.", this);
            return null;
        }
    }
}

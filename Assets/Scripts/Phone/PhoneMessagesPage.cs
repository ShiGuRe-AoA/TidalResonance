using UnityEngine;
using UnityEngine.UI;
using TidalResonance.Characters;

namespace TidalResonance.Phone
{
    public sealed class PhoneMessagesPage : MonoBehaviour
    {
        public Button back;
        public RectTransform content;
        public PhoneContactCard cardPrefab;
        public Character_SO[] contacts;
        public event System.Action<Character_SO> ContactSelected;

        private void Awake()
        {
            foreach (var character in contacts) AddContact(character);
        }

        public void AddContact(Character_SO character)
        {
            if (!character || character == GetComponentInParent<PhoneManager>(true)?.owner) return;
            character.TryGetEmotionSprite(Emotion.Neutral, out var photo);
            Instantiate(cardPrefab, content).Bind(character.DisplayName, photo,
                () => ContactSelected?.Invoke(character));
        }
    }
}

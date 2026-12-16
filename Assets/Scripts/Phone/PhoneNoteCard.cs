using UnityEngine;
using UnityEngine.UI;
using TidalResonance.Characters;

namespace TidalResonance.Phone
{
    public sealed class PhoneNoteCard : MonoBehaviour
    {
        public Text title, preview;
        public Button button;
        [TextArea(3, 10)] public string body;

        public void Bind(string heading, string text, UnityEngine.Events.UnityAction select)
        {
            title.text = heading;
            body = text ?? string.Empty;
            preview.text = body.Replace('\n', ' ');
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(select);
        }
    }
}

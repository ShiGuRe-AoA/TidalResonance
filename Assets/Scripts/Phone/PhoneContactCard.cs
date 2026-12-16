using UnityEngine;
using UnityEngine.UI;
using TidalResonance.Characters;

namespace TidalResonance.Phone
{
    public sealed class PhoneContactCard : MonoBehaviour
    {
        public Image avatar;
        public Text nickname;
        public Button button;

        public void Bind(string nameText, Sprite photo, UnityEngine.Events.UnityAction select)
        {
            nickname.text = nameText;
            avatar.sprite = photo;
            avatar.enabled = photo != null;
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(select);
        }
    }
}

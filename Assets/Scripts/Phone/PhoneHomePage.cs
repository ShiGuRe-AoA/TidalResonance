using UnityEngine;
using UnityEngine.UI;
using TidalResonance.Characters;

namespace TidalResonance.Phone
{
    public sealed class PhoneHomePage : MonoBehaviour
    {
        public Button messages, notes, flashlight, clues;
        public Text timeLabel;

        public void Bind(PhoneManager phone)
        {
            clues.onClick.AddListener(phone.OpenClues);
            messages.onClick.AddListener(phone.OpenMessages);
            notes.onClick.AddListener(phone.OpenNotes);
            flashlight.onClick.AddListener(phone.OpenFlashlight);
        }
    }
}

using UnityEngine;
using UnityEngine.UI;
using TidalResonance.Characters;

namespace TidalResonance.Phone
{
    using TidalResonance.VFX;

    public sealed class PhoneFlashlightPage : MonoBehaviour
    {
        public Button back, power;
        public Image indicator;
        public Text status;
        private HeightPointLight target;
        private GameObject fixture;
        public bool IsOn { get; private set; }
        public event System.Action<bool> PowerChanged;

        private void Awake() => power.onClick.AddListener(() => SetPower(!IsOn));
        private void OnEnable() => Refresh();

        // Bind only the player's dedicated flashlight, leaving ambient lights alone.
        public void Bind(PlayerCharacterCore player)
        {
            if (fixture) fixture.SetActive(false);
            var holder = player ? player.Flashlight : null;
            fixture = holder ? holder.gameObject : null;
            target = holder ? holder.GetComponentInChildren<HeightPointLight>(true) : null;
            IsOn = false;
            power.interactable = target;
            Refresh();
        }

        public void SetPower(bool value)
        {
            IsOn = value && target;
            Refresh();
            PowerChanged?.Invoke(IsOn);
        }

        private void Refresh()
        {
            if (fixture) fixture.SetActive(IsOn);
            if (target)
            {
                target.gameObject.SetActive(IsOn);
                target.enabled = IsOn;
            }
            indicator.color = IsOn ? new Color32(255,220,110,255) : new Color32(213,208,243,255);
            status.text = IsOn ? "关闭手电筒" : "打开手电筒";
        }

        private void OnDestroy()
        {
            if (fixture) fixture.SetActive(false);
        }
    }
}

using UnityEngine;
using UnityEngine.UI;
using TidalResonance.Characters;

namespace TidalResonance.Phone
{
    using UnityEngine.Rendering.Universal;

    public sealed class PhoneFlashlightPage : MonoBehaviour
    {
        public Button back, power;
        public Image indicator;
        public Text status;
        [SerializeField] private Light2D target;
        public bool IsOn { get; private set; }
        public event System.Action<bool> PowerChanged;

        private void Awake() => power.onClick.AddListener(() => SetPower(!IsOn));
        private void OnEnable() => Refresh();

        // Bind only the player's dedicated flashlight, leaving ambient lights alone.
        public void BindLight(Light2D lightSource)
        {
            if (target && target != lightSource) target.enabled = false;
            target = lightSource;
            Refresh();
        }

        public void SetPower(bool value)
        {
            IsOn = value;
            Refresh();
            PowerChanged?.Invoke(value);
        }

        private void Refresh()
        {
            if (target) target.enabled = IsOn;
            indicator.color = IsOn ? new Color32(255,220,110,255) : new Color32(213,208,243,255);
            status.text = IsOn ? "关闭手电筒" : "打开手电筒";
        }

        private void OnDestroy()
        {
            if (target) target.enabled = false;
        }
    }
}

using UnityEngine;
using UnityEngine.Events;

namespace TidalResonance
{
    // Put this on an always-active host when controlling a target's active state.
    public sealed class WorldFlagBinding : MonoBehaviour
    {
        [SerializeField] string flag;
        [SerializeField] bool invert;
        [SerializeField] UnityEvent<bool> onValue = new();
        WorldEventManager manager;

        void OnEnable() => Bind();
        void Start() => Bind(); // The fallback clock can be created after OnEnable.

        void Bind()
        {
            if (manager != null || WorldEventManager.Instance == null) return;
            manager = WorldEventManager.Instance;
            manager.FlagChanged += Changed;
            manager.Reset += Refresh;
            Refresh();
        }

        void OnDisable()
        {
            if (manager == null) return;
            manager.FlagChanged -= Changed;
            manager.Reset -= Refresh;
            manager = null;
        }

        void Changed(string key, bool value)
        {
            if (key == flag) onValue.Invoke(value ^ invert);
        }

        void Refresh() => onValue.Invoke(manager.HasFlag(flag) ^ invert);
    }
}

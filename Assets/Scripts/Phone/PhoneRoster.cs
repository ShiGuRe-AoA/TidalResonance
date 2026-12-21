using UnityEngine;
using TidalResonance.Characters;

namespace TidalResonance.Phone
{
    // Lives on the canvas, independent of the phone that is currently visible.
    public sealed class PhoneRoster : MonoBehaviour
    {
        private PhoneManager current;
        private PhoneManager[] devices;
        private PlayerCharacterCore bound;

        internal void Initialize(PhoneManager original)
        {
            current = original;
            original.Bind(null);
            var variants = Resources.LoadAll<PhoneManager>("Phones");
            devices = new PhoneManager[variants.Length + 1];
            devices[0] = original;
            for (int i = 0; i < variants.Length; i++)
            {
                var device = Instantiate(variants[i], transform, false);
                device.gameObject.SetActive(false);
                devices[i + 1] = device;
            }
            Update();
        }

        private void Update()
        {
            // A cutscene can suspend the current phone until its reveal is over.
            if (!current || !current.gameObject.activeSelf) return;
            var player = PlayerCharacterCore.ActivePlayer;
            if (player == bound && (!player || current.Player == player)) return;
            current.Bind(null);
            bound = player;
            if (!player) return;
            foreach (var device in devices)
            {
                if (!device.owner || device.owner.CharacterId != player.CharacterId) continue;
                if (device != current)
                {
                    current.gameObject.SetActive(false);
                    device.transform.SetSiblingIndex(current.transform.GetSiblingIndex());
                    current = device;
                    current.gameObject.SetActive(true);
                }
                current.Bind(player);
                return;
            }
        }
    }
}

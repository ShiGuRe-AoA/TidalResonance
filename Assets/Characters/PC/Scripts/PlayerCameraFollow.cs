using Cinemachine;
using UnityEngine;

namespace TidalResonance.Characters
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CinemachineVirtualCamera))]
    public sealed class PlayerCameraFollow : MonoBehaviour
    {
        private CinemachineVirtualCamera virtualCamera;

        private void Awake() => virtualCamera = GetComponent<CinemachineVirtualCamera>();

        private void Update()
        {
            var player = PlayerCharacterCore.ActivePlayer;
            Transform target = player != null ? player.transform : null;
            if (virtualCamera.Follow == target)
                return;

            virtualCamera.Follow = target;
            virtualCamera.PreviousStateIsValid = false;
        }
    }
}

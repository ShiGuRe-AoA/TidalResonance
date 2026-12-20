using Cinemachine;
using UnityEngine;

namespace TidalResonance.Characters
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CinemachineVirtualCamera))]
    public sealed class PlayerCameraFollow : MonoBehaviour
    {
        private CinemachineVirtualCamera virtualCamera;

        private TownFlood flood;

        private void Awake()
        {
            virtualCamera = GetComponent<CinemachineVirtualCamera>();
            if (!TryGetComponent(out flood)) flood = gameObject.AddComponent<TownFlood>();
            if (!TryGetComponent<QuakeShake>(out _)) gameObject.AddComponent<QuakeShake>();
        }

        private void Update()
        {
            var player = PlayerCharacterCore.ActivePlayer;
            Transform target = flood.CameraTarget ? flood.CameraTarget : player ? player.transform : null;
            if (virtualCamera.Follow == target)
                return;

            virtualCamera.Follow = target;
            virtualCamera.PreviousStateIsValid = false;
        }
    }
}

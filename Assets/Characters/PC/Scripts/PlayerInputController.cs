using UnityEngine;

namespace TidalResonance.Characters
{
    [DisallowMultipleComponent]
    public sealed class PlayerInputController : MonoBehaviour
    {
        private PlayerCharacterCore character;

        private void Awake() => character = GetComponent<PlayerCharacterCore>();

        private void OnDisable()
        {
            if (character != null)
                character.ReadPlayerMovement(Vector2.zero);
        }

        private void Update()
        {
            if (character == null || !character.IsPlayerControlled)
                return;

            if (PlayerInputBlock.IsBlocked || Time.timeScale == 0f)
            {
                character.ReadPlayerMovement(Vector2.zero);
                return;
            }

            float x = Axis(KeyCode.D, KeyCode.RightArrow, KeyCode.A, KeyCode.LeftArrow);
            float y = Axis(KeyCode.W, KeyCode.UpArrow, KeyCode.S, KeyCode.DownArrow);
            character.ReadPlayerMovement(new Vector2(x, y));

            if (Input.GetKeyDown(KeyCode.E))
                character.RequestInteraction();
        }

        private static float Axis(KeyCode positive, KeyCode positiveArrow, KeyCode negative, KeyCode negativeArrow)
        {
            int forward = Input.GetKey(positive) || Input.GetKey(positiveArrow) ? 1 : 0;
            int backward = Input.GetKey(negative) || Input.GetKey(negativeArrow) ? 1 : 0;
            return forward - backward;
        }
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.Characters
{
    [CreateAssetMenu(fileName = "Character_SO", menuName = "Tidal Resonance/Character")]
    public sealed class Character_SO : ScriptableObject
    {
        [Serializable]
        private sealed class SpriteMapping
        {
            public Emotion key = Emotion.Neutral;
            public Sprite sprite = null;
        }

        [SerializeField] private string characterId = "";
        [SerializeField] private string displayName = "";
        [SerializeField] private RuntimeAnimatorController animationController = null;
        [SerializeField] private List<SpriteMapping> emotionSprites = new List<SpriteMapping>();
        [SerializeField] private List<SpriteMapping> portraitSprites = new List<SpriteMapping>();

        public string CharacterId => characterId;
        public string DisplayName => displayName;
        public RuntimeAnimatorController AnimationController => animationController;

        public bool TryGetEmotionSprite(Emotion emotion, out Sprite sprite) =>
            TryGetSprite(emotionSprites, emotion, out sprite) ||
            TryGetPortraitSprite(emotion, out sprite);

        public bool TryGetPortraitSprite(Emotion emotion, out Sprite sprite) =>
            TryGetSprite(portraitSprites, emotion, out sprite);

        private static bool TryGetSprite(List<SpriteMapping> mappings, Emotion emotion, out Sprite sprite)
        {
            sprite = null;

            foreach (var mapping in mappings)
            {
                if (mapping != null && mapping.sprite != null && mapping.key == emotion)
                {
                    sprite = mapping.sprite;
                    return true;
                }
            }

            return false;
        }
    }
}

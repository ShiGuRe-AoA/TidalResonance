using System;
using TMPro;
using TidalResonance.Characters;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TidalResonance
{
    [DisallowMultipleComponent]
    public sealed class DialogWindow : MonoBehaviour, IPointerClickHandler
    {
        [Header("Speaker")]
        [SerializeField] private Image portrait;
        [SerializeField, Min(0.01f)] private float portraitScale = 0.82f;
        [SerializeField] private GameObject namePanel;
        [SerializeField] private TMP_Text speakerName;

        [SerializeField] private Image illustration;

        [Header("Line")]
        [SerializeField] private TMP_Text body;
        [SerializeField] private ScrollRect scroll;
        [SerializeField] private RectTransform continueMark;
        [SerializeField, Min(1)] private float charactersPerSecond = 30f;

        private IDisposable inputLease;
        private int openedFrame;
        private int characterCount;
        private float revealed;
        private float lineSpeed;
        private bool hasPortrait;
        private float previousWidth;
        private Vector2 markPosition;
        public bool IsOpen => inputLease != null;
        private bool Complete => body.maxVisibleCharacters >= characterCount;

        private void Awake()
        {
            markPosition = continueMark.anchoredPosition;
            // An active instance placed manually in a scene starts closed.
            if (!IsOpen) gameObject.SetActive(false);
        }

        internal bool Open(Character_SO speaker, Emotion emotion, string text, Sprite picture, float speed)
        {
            if (IsOpen || !enabled) return false;
            lineSpeed = speed > 0 ? speed : charactersPerSecond;
            inputLease = PlayerInputBlock.Acquire();
            try
            {
                transform.SetAsLastSibling();
                gameObject.SetActive(true);
                if (EventSystem.current && !EventSystem.current.alreadySelecting)
                    EventSystem.current.SetSelectedGameObject(null);
                PresentLine(speaker, emotion, text, picture);
                return true;
            }
            catch
            {
                Close();
                throw;
            }
        }

        // Replacing a line never changes the lifetime of the modal or its input lease.
        private void PresentLine(Character_SO speaker, Emotion emotion, string text, Sprite picture)
        {
            Sprite sprite = null;
            if (speaker && !speaker.TryGetPortraitSprite(emotion, out sprite) && emotion != Emotion.Neutral)
                speaker.TryGetPortraitSprite(Emotion.Neutral, out sprite);

            speakerName.text = speaker ? speaker.DisplayName : string.Empty;
            namePanel.SetActive(speaker && !string.IsNullOrWhiteSpace(speakerName.text));
            portrait.sprite = sprite;
            hasPortrait = sprite != null;
            if (hasPortrait)
                portrait.rectTransform.sizeDelta = sprite.rect.size * portraitScale;
            portrait.gameObject.SetActive(hasPortrait);

            if (illustration)
            {
                illustration.sprite = picture;
                illustration.gameObject.SetActive(picture != null);
            }

            openedFrame = Time.frameCount;
            revealed = 0;
            body.text = text;
            body.maxVisibleCharacters = int.MaxValue;
            scroll.StopMovement();
            body.rectTransform.anchoredPosition = Vector2.zero;
            Canvas.ForceUpdateCanvases();
            LayoutText();
            characterCount = text.Length == 0 ? 0 : body.textInfo.characterCount;
            SetVisible(0);
        }

        private void LayoutText()
        {
            var viewport = scroll.viewport;
            previousWidth = ((RectTransform)transform).rect.width;
            viewport.anchorMax = new Vector2(hasPortrait ? .73f : 1f, 1);
            continueMark.anchorMin = continueMark.anchorMax = new Vector2(viewport.anchorMax.x, 0);
            float height = body.GetPreferredValues(body.text, viewport.rect.width, Mathf.Infinity).y;
            body.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
                Mathf.Max(viewport.rect.height, Mathf.Ceil(height) + 6));
            body.ForceMeshUpdate();
        }

        private void Update()
        {
            if (!IsOpen || Time.frameCount == openedFrame) return;
            if (!EventSystem.current && Input.GetMouseButtonDown(0))
            {
                Advance();
                return;
            }

            if (!Mathf.Approximately(previousWidth, ((RectTransform)transform).rect.width))
                LayoutText();

            if (Complete)
            {
                continueMark.anchoredPosition = markPosition + Vector2.up * (3f * Mathf.Sin(Time.unscaledTime * 4));
                return;
            }

            // Avoid skipping a line after a slow first font upload or an app resume.
            revealed += Mathf.Min(.1f, Time.unscaledDeltaTime) * Mathf.Max(1, lineSpeed);
            int next = Mathf.Min(characterCount, Mathf.FloorToInt(revealed));
            if (next != body.maxVisibleCharacters) SetVisible(next);
        }

        private void SetVisible(int count)
        {
            body.maxVisibleCharacters = count;
            continueMark.gameObject.SetActive(Complete);
            scroll.vertical = body.rectTransform.rect.height > scroll.viewport.rect.height;
            if (!scroll.vertical || count == 0) return;
            // Keep the current line in view. The entire message remains scrollable after a skip.
            var info = body.textInfo;
            int line = info.characterInfo[count - 1].lineNumber;
            float bottom = -info.lineInfo[line].descender + 4f;
            float offset = Mathf.Clamp(bottom - scroll.viewport.rect.height, 0,
                body.rectTransform.rect.height - scroll.viewport.rect.height);
            body.rectTransform.anchoredPosition = Vector2.up * offset;
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left && eventData.eligibleForClick)
                Advance();
        }

        public void Advance()
        {
            if (!IsOpen || Time.frameCount == openedFrame) return;
            if (!Complete) SetVisible(characterCount);
            else Close();
        }

        public void Close() => gameObject.SetActive(false);

        private void OnDisable()
        {
            if (illustration)
            {
                illustration.sprite = null;
                illustration.gameObject.SetActive(false);
            }
            inputLease?.Dispose();
            inputLease = null;
            if (gameObject.activeSelf && !enabled) gameObject.SetActive(false);
        }
    }
}

using UnityEngine;
using UnityEngine.UI;


namespace TidalResonance.Phone
{
    using System.Collections;

    public sealed class PhoneManager : MonoBehaviour
    {
        public PhoneHomePage home;
        public PhoneMessagesPage messages;
        public PhoneNotesPage notes;
        public PhoneFlashlightPage flashlight;
        public Button openButton, backButton;
        public Animation transitions;
        public CanvasGroup controls;
        public RectTransform pages;
        public CanvasGroup blackout;

        public bool IsOpen { get; private set; }
        public bool IsTransitioning { get; private set; }
        private MonoBehaviour current;

        private void Awake()
        {
            openButton.onClick.AddListener(Open);
            backButton.onClick.AddListener(Back);
            home.Bind(this);
            messages.back.onClick.AddListener(Back);
            notes.back.onClick.AddListener(Back);
            flashlight.back.onClick.AddListener(Back);
            notes.Selected += ShowNote;
        }

        private void OnEnable()
        {
            IsOpen = IsTransitioning = false;
            controls.interactable = true;
            openButton.gameObject.SetActive(true);
            Show(home);
            pages.localScale = Vector3.one;
            pages.anchoredPosition = Vector2.zero;
            Sample("Phone", 0);
        }

        private void OnDisable() => StopAllCoroutines();

        private void Update()
        {
            if (IsOpen && !Dialog.IsOpen && Input.GetKeyDown(KeyCode.Escape)) Back();
        }

        private void Show(MonoBehaviour target)
        {
            home.gameObject.SetActive(false);
            messages.gameObject.SetActive(false);
            notes.gameObject.SetActive(false);
            flashlight.gameObject.SetActive(false);
            current = target;
            current.gameObject.SetActive(true);
        }

        public void Open()
        {
            if (IsOpen || IsTransitioning) return;
            if (current != home) Show(home);
            IsOpen = true;
            openButton.gameObject.SetActive(false);
            StartCoroutine(Animate("Phone"));
        }

        public void OpenMessages() => Launch(messages, "Messages");
        public void OpenNotes() => Launch(notes, "Notes");
        public void OpenFlashlight() => Launch(flashlight, "Flashlight");

        private void Launch(MonoBehaviour page, string clip)
        {
            if (!IsOpen || IsTransitioning || current != home) return;
            Show(page);
            StartCoroutine(Animate(clip));
        }

        private void ShowNote(PhoneNoteCard card)
        {
            if (IsTransitioning || current != notes) return;
            notes.Read(card);
            StartCoroutine(Animate("Read"));
        }

        public void Close()
        {
            if (!IsOpen || IsTransitioning) return;
            IsOpen = false;
            StartCoroutine(Animate("Phone", true));
        }

        public void Back()
        {
            if (!IsOpen || IsTransitioning) return;
            if (current == home)
            {
                Close();
            }
            else if (current == notes && notes.IsReading)
            {
                notes.ShowList();
                StartCoroutine(Animate("Read"));
            }
            else
            {
                Show(home);
                StartCoroutine(Animate("Home"));
            }
        }

        // Sample authored legacy clips on unscaled time so UI also works during pause.
        private void Sample(string key, float t)
        {
            var clip = transitions.GetClip(key);
            clip.SampleAnimation(gameObject, t * clip.length);
        }

        private IEnumerator Animate(string key, bool reverse = false)
        {
            IsTransitioning = true;
            controls.interactable = false;
            float duration = transitions.GetClip(key).length;
            for (float elapsed = 0; elapsed < duration; elapsed += Time.unscaledDeltaTime)
            {
                float t = elapsed / duration;
                Sample(key, reverse ? 1 - t : t);
                yield return null;
            }
            Sample(key, reverse ? 0 : 1);
            openButton.gameObject.SetActive(!IsOpen);
            controls.interactable = true;
            IsTransitioning = false;
        }
    }
}

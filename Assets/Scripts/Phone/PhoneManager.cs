using UnityEngine;
using UnityEngine.UI;
using TidalResonance.Characters;


namespace TidalResonance.Phone
{
    using System.Collections;

    public sealed class PhoneManager : MonoBehaviour
    {
        public Character_SO owner;
        public PlayerCharacterCore Player { get; private set; }
        public PhoneClueBoard board;
        private System.IDisposable landscapeInput;
        private RectTransform Root => (RectTransform)transform;

        public PhoneHomePage home;
        public PhoneMessagesPage messages;
        public PhoneNotesPage notes;
        public PhoneFlashlightPage flashlight;
        public Button openButton, backButton;
        public Animation transitions;
        public CanvasGroup controls;
        public RectTransform pages;
        public CanvasGroup blackout;
        [SerializeField] private Text standbyTime;
        private int displayedMinute = -1;

        public bool IsOpen { get; private set; }
        public bool IsTransitioning { get; private set; }
        private MonoBehaviour current;
        private PhonePhotos photos;
        private bool inPhotos;
        private bool startInAlbum;

        private void Awake()
        {
            openButton.onClick.AddListener(Open);
            backButton.onClick.AddListener(Back);
            photos = GetComponent<PhonePhotos>();
            if (photos) photos.Initialize(this);
            home.Bind(this);
            board.back.onClick.AddListener(Back);
            messages.back.onClick.AddListener(Back);
            notes.back.onClick.AddListener(Back);
            flashlight.back.onClick.AddListener(Back);
            notes.Selected += ShowNote;
        }

        private void Start()
        {
            if (transform.parent.GetComponent<PhoneRoster>()) return;
            // Keep the height-field and fog passes behind UI, below dialog and day transitions.
            var overlay = new GameObject("PhoneCanvas", typeof(Canvas), typeof(CanvasScaler),
                typeof(GraphicRaycaster), typeof(PhoneRoster));
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(overlay, gameObject.scene);
            overlay.layer = gameObject.layer;
            var canvas = overlay.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 50;
            var scaler = overlay.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 1;
            transform.SetParent(overlay.transform, false);
            overlay.GetComponent<PhoneRoster>().Initialize(this);
        }

        internal void Bind(PlayerCharacterCore player)
        {
            Player = player;
            flashlight.Bind(player);
            openButton.interactable = player;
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
            RefreshClock();
        }

        private void OnDisable()
        {
            StopAllCoroutines();
            if (inPhotos) photos.Hide();
            ReleaseLandscape();
            if (flashlight && flashlight.IsOn) flashlight.SetPower(false);
        }

        private void RefreshClock()
        {
            var clock = GameClock.Instance;
            if (!clock) return;
            int minute = (int)clock.Seconds / 600 * 10;
            if (minute == displayedMinute) return;
            displayedMinute = minute;
            standbyTime.text = home.timeLabel.text = $"{minute / 60:00}:{minute % 60:00}";
        }

        private void Update()
        {
            RefreshClock();
            if (current == board && !IsTransitioning) Fit(1);
            if (IsOpen && !Dialog.IsOpen && Input.GetKeyDown(KeyCode.Escape)) Back();
        }

        private void Show(MonoBehaviour target)
        {
            board.gameObject.SetActive(false);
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

        public void OpenClues()
        {
            if (!IsOpen || IsTransitioning || current != home || Dialog.IsOpen) return;
            landscapeInput = PlayerInputBlock.Acquire();
            Show(board);
            StartCoroutine(Rotate(false));
        }

        internal void OpenPhotos(bool album)
        {
            if (!photos || !Player || !IsOpen || IsTransitioning || current != home || Dialog.IsOpen) return;
            landscapeInput = PlayerInputBlock.Acquire();
            inPhotos = true;
            startInAlbum = album;
            home.gameObject.SetActive(false);
            StartCoroutine(Rotate(false));
        }

        private void Fit(float t)
        {
            var screen = (RectTransform)pages.parent;
            var canvas = (RectTransform)transform.parent;
            Vector2 size = screen.rect.size;
            float x = canvas.rect.width / size.y, y = canvas.rect.height / size.x;
            float scale = inPhotos ? Mathf.Max(x, y) : Mathf.Min(x, y);
            Root.localRotation = Quaternion.Euler(0, 0, -90 * t);
            Root.localScale = Vector3.one * Mathf.Lerp(1, scale, t);
            // The glass is offset towards the speaker. Center the glass, not the casing.
            Root.anchoredPosition = -t * (Vector2)(Root.localRotation * (screen.localPosition * Root.localScale.x));
        }

        private void ReleaseLandscape()
        {
            inPhotos = false;
            landscapeInput?.Dispose();
            landscapeInput = null;
        }

        private IEnumerator Rotate(bool returning, bool close = false)
        {
            IsTransitioning = true;
            controls.interactable = false;
            if (inPhotos && returning) photos.Hide();
            for (float time = 0; time < .28f; time += Time.unscaledDeltaTime)
            {
                float t = Mathf.SmoothStep(0, 1, time / .28f);
                Fit(returning ? 1-t : t);
                yield return null;
            }
            Fit(returning ? 0 : 1);
            if (returning)
            {
                ReleaseLandscape();
                Show(home);
            }
            else if (inPhotos)
            {
                // The full-screen pages are siblings of the shell mask in this prefab.
                Fit(0);
                photos.Show(startInAlbum);
            }
            controls.interactable = true;
            IsTransitioning = false;
            if (close) Close();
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
            if (inPhotos || current == board) { StartCoroutine(Rotate(true, true)); return; }
            IsOpen = false;
            StartCoroutine(Animate("Phone", true));
        }

        public void Back()
        {
            if (!IsOpen || IsTransitioning) return;
            if (inPhotos && photos.StepBack()) return;
            if (inPhotos || current == board) StartCoroutine(Rotate(true));
            else if (current == home)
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

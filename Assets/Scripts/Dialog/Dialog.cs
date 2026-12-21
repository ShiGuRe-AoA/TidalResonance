using TidalResonance.Characters;
using UnityEngine;
using UnityEngine.UI;

namespace TidalResonance
{
    /// <summary>One active conversation. Show returns false if the window is busy or unavailable.</summary>
    public static class Dialog
    {
        private static DialogWindow window;
        private static DialogSettings settings;
        private static DialogTable table;

        public static bool ShowByKey(string idKey)
        {
            if (IsOpen) return false;
            if (!table) table = Resources.Load<DialogTable>("DialogTable");
            if (!table)
            {
                Debug.LogError("Missing Resources/DialogTable.asset");
                return false;
            }
            var player = PlayerCharacterCore.ActivePlayer;
            string playerId = player ? player.CharacterId : null;
            if (!table.Resolve(idKey, playerId, out var line)) return false;
            return Present(line.currentPlayer ? playerId : line.characterId?.Trim(), line.emotion,
                line.text, line.illustration, line.charactersPerSecond);
        }

        public static bool IsOpen => window && window.IsOpen;

        public static bool Show(string characterId = null, Emotion? emotion = null, string text = null) =>
            Show(characterId, emotion, text, null);

        public static bool Show(string characterId, Emotion? emotion, string text, Sprite illustration) =>
            Present(characterId, emotion, text, illustration, 0);

        private static bool Present(string characterId, Emotion? emotion, string text, Sprite illustration, float speed)
        {
            if (IsOpen) return false;
            if (!settings) settings = Resources.Load<DialogSettings>("DialogSettings");
            if (!settings || !settings.WindowPrefab)
            {
                Debug.LogError("Dialog needs Resources/DialogSettings with a window prefab.");
                return false;
            }

            if (!IsAvailable(window))
                window = FindOrCreateWindow();

            return window.Open(settings.Resolve(characterId), emotion ?? Emotion.Neutral, text ?? string.Empty, illustration, speed);
        }

        public static void Close()
        {
            if (IsOpen) window.Close();
        }

        private static bool IsAvailable(DialogWindow candidate) =>
            candidate && candidate.enabled && candidate.transform.parent &&
            candidate.transform.parent.gameObject.activeInHierarchy;

        private static DialogWindow FindOrCreateWindow()
        {
            foreach (var candidate in Object.FindObjectsByType<DialogWindow>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!IsAvailable(candidate)) continue;
                var host = candidate.GetComponentInParent<Canvas>(true);
                if (!host) continue;
                // The height-field pass composites over camera-space UI. Keep the original
                // scene instance and render it after that pass, without moving other HUDs.
                var canvas = host.rootCanvas;
                if (canvas.renderMode == RenderMode.ScreenSpaceCamera && canvas.worldCamera &&
                    canvas.worldCamera.TryGetComponent<VFX.HeightLightCamera>(out _))
                {
                    var overlay = CreateOverlay();
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(
                        overlay.gameObject, candidate.gameObject.scene);
                    candidate.transform.SetParent(overlay.transform, false);
                }
                return candidate;
            }

            // Scenes without a dialog instance get their own overlay, released on scene unload.
            return Object.Instantiate(settings.WindowPrefab, CreateOverlay().transform, false);
        }

        private static Canvas CreateOverlay()
        {
            var canvas = new GameObject("DialogCanvas", typeof(Canvas), typeof(CanvasScaler),
                typeof(GraphicRaycaster)).GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            var scaler = canvas.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = .5f;
            return canvas;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            window = null;
            settings = null;
            table = null;
        }
    }
}

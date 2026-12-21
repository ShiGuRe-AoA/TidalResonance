using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TidalResonance.Phone
{
    public sealed class PhoneClueBoard : MonoBehaviour, IDragHandler, IScrollHandler
    {
        [System.Serializable]
        public struct Clue
        {
            public string id;
            public GameObject card;
            public bool revealed;
        }

        [System.Serializable]
        public struct Connection
        {
            public GameObject thread;
            public GameObject from, to;
        }

        public Clue[] clues;
        public Connection[] links;
        public RectTransform viewport, content;
        public Button back, reset;
        public Text percent;

        private void Awake()
        {
            // Legacy Text rasterizes at the canvas scale, before the handset zoom.
            foreach (var label in GetComponentsInChildren<Text>(true))
            {
                label.fontSize *= 3;
                label.rectTransform.sizeDelta *= 3;
                label.rectTransform.localScale /= 3;
            }
            if (reset) reset.onClick.AddListener(Center);
            Refresh();
            Center();
        }

        public void Unlock(string id)
        {
            for (int i = 0; i < clues.Length; i++)
                if (clues[i].id == id) clues[i].revealed = true;
            Refresh();
        }

        private void Refresh()
        {
            foreach (var clue in clues) clue.card.SetActive(clue.revealed);
            foreach (var link in links)
                link.thread.SetActive(link.from.activeSelf && link.to.activeSelf);
        }

        public void Center() => Place(Vector2.zero, 1f);

        private void Place(Vector2 position, float zoom)
        {
            Vector2 limit = Vector2.Max(Vector2.zero, (content.rect.size * zoom - viewport.rect.size) * .5f);
            content.localScale = Vector3.one * zoom;
            content.anchoredPosition = Vector2.Min(limit, Vector2.Max(-limit, position));
            percent.text = Mathf.RoundToInt(zoom * 100) + "%";
        }

        private bool Local(Vector2 screen, Camera camera, out Vector2 point) =>
            RectTransformUtility.ScreenPointToLocalPointInRectangle(viewport, screen, camera, out point);

        public void OnDrag(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Right || Dialog.IsOpen) return;
            if (Local(e.position, e.pressEventCamera, out var now) &&
                Local(e.position - e.delta, e.pressEventCamera, out var before))
                Place(content.anchoredPosition + now - before, content.localScale.x);
        }

        public void OnScroll(PointerEventData e)
        {
            if (Dialog.IsOpen || !Local(e.position, e.enterEventCamera, out var cursor) ||
                !viewport.rect.Contains(cursor)) return;
            float scale = content.localScale.x;
            float next = Mathf.Clamp(scale * Mathf.Pow(1.15f, e.scrollDelta.y), .75f, 2.5f);
            Place(cursor + (content.anchoredPosition - cursor) * (next / scale), next);
        }
    }
}

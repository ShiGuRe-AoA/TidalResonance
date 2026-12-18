using UnityEngine;
using UnityEngine.UI;
using TidalResonance.Characters;

namespace TidalResonance.Phone
{
    public sealed class PhoneNotesPage : MonoBehaviour
    {
        [System.Serializable]
        public class Note
        {
            public string title;
            [TextArea(3, 10)] public string text;
        }

        public Button back;
        public PhoneNoteCard cardPrefab;
        public ScrollRect list, reader;
        public Text heading, body;
        public Note[] initialNotes;
        public bool IsReading => reader.gameObject.activeSelf;
        public event System.Action<PhoneNoteCard> Selected;

        private void Awake()
        {
            foreach (var note in initialNotes) AddNote(note.title, note.text);
        }

        private void OnEnable() => ShowList();

        public void AddNote(string title, string text)
        {
            var card = Instantiate(cardPrefab, list.content);
            card.Bind(title, text, () => Selected?.Invoke(card));
        }

        public void Read(PhoneNoteCard note)
        {
            list.gameObject.SetActive(false);
            heading.text = note.title.text;
            body.text = note.body;
            reader.gameObject.SetActive(true);
            reader.StopMovement();
            reader.content.anchoredPosition = Vector2.zero;
        }

        public void ShowList()
        {
            reader.gameObject.SetActive(false);
            heading.text = "笔记本";
            list.gameObject.SetActive(true);
        }
    }
}

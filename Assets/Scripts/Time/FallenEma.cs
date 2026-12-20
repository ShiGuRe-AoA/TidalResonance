using TidalResonance.Characters;
using UnityEngine;

namespace TidalResonance
{
    public sealed class FallenEma : NpcInteractionTarget
    {
        [SerializeField] private Sprite inspection;
        [SerializeField] private Transform plaque;
        [SerializeField] private Transform shadow;
        [SerializeField] private Vector2 hangingOffset = new(-.27f, 1.03f);
        private const string Fallen = "Shrine.EmaFallen";
        private const float Duration = .76f;
        private WorldEventManager world;
        private float elapsed;
        private bool falling, grounded;

        protected override void OnEnable()
        {
            base.OnEnable();
            if (enabled) Bind();
        }

        private void Start() => Bind();

        private void Bind()
        {
            if (world != null || WorldEventManager.Instance == null) return;
            world = WorldEventManager.Instance;
            world.FlagChanged += Changed;
            world.Reset += Restore;
            Restore();
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            if (world == null) return;
            world.FlagChanged -= Changed;
            world.Reset -= Restore;
            world = null;
        }

        private void Restore()
        {
            falling = false;
            grounded = world.HasFlag(Fallen);
            shadow.gameObject.SetActive(grounded);
            plaque.localPosition = grounded ? Vector3.zero : (Vector3)hangingOffset;
            plaque.localScale = grounded ? new Vector3(1, .78f, 1) : Vector3.one;
            plaque.localRotation = Quaternion.Euler(0, 0, grounded ? -13 : 0);
        }

        private void Changed(string key, bool value)
        {
            if (key != Fallen) return;
            if (!value) { Restore(); return; }
            elapsed = 0;
            falling = true;
            grounded = false;
            shadow.gameObject.SetActive(true);
        }

        private void Update()
        {
            if (!falling || !GameClock.Instance || GameClock.Instance.Paused) return;
            elapsed += Time.deltaTime;
            if (elapsed >= Duration) { Restore(); return; }
            float t = Mathf.Clamp01((elapsed - .09f) / .45f);
            float bounce = Mathf.Clamp01((elapsed - .54f) / .22f);
            plaque.localPosition = new Vector3(hangingOffset.x * (1-t),
                hangingOffset.y * (1-t*t) + .32f*bounce*(1-bounce), 0);
            plaque.localRotation = Quaternion.Euler(0, 0,
                12 * Mathf.Sin(elapsed * 43) * (1-t) - 38*t + 25*bounce);
            plaque.localScale = new Vector3(1, 1 - .22f*t, 1);
        }

        public override bool CanUse(NpcCharacterCore actor) =>
            grounded && actor && actor.IsPlayerControlled && !Dialog.IsOpen;

        public override string Prompt(NpcCharacterCore actor) => "检查绘马";

        public override bool Use(NpcCharacterCore actor)
        {
            if (!CanUse(actor)) return false;
            string line = actor.CharacterId == "XiaoHe"
                ? "这是我前几天才挂上去的绘马……怎么就给震掉了？总觉得有点不吉利。"
                : "是小禾前几天挂上去的绘马。我们三个还手牵着手呢……竟然被震掉了，真不吉利。";
            if (!Dialog.Show(actor.CharacterId, Emotion.Worried, line, inspection)) return false;
            MarkUsed(actor);
            return true;
        }
    }
}

using System;
using System.Linq;
using UnityEngine;

namespace TidalResonance.Characters
{
    [DisallowMultipleComponent]
    public sealed class PlayerInteraction : MonoBehaviour
    {
        [SerializeField, Min(.01f)] private float range = .48f;
        private PlayerCharacterCore actor;
        private static PlayerInteraction pending;
        private NpcAction action;
        private string feedback;
        private float until;
        private GUIStyle style;

        // Includes failed attempts. The captured ID can be used verbatim in a Replay action.
        public event Action<double, Vector2, NpcAction, bool> Resolved;

        private void Awake() => actor = GetComponent<PlayerCharacterCore>();

        private void OnEnable()
        {
            actor.InteractionRequested += Request;
            actor.ControlChanged += ControlChanged;
        }

        private void ControlChanged(bool controlled)
        {
            if (!controlled && pending == this) CancelPending();
            until = 0;
        }

        private void OnDisable()
        {
            actor.InteractionRequested -= Request;
            actor.ControlChanged -= ControlChanged;
            ControlChanged(false);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void CancelPending()
        {
            pending = null;
            var player = PlayerCharacterCore.ActivePlayer;
            if (player && player.TryGetComponent<PlayerInteraction>(out var ui)) ui.until = 0;
        }

        private void Request(Vector2 facing)
        {
            var clock = GameClock.Instance;
            if (pending || !clock || clock.Paused || clock.HasEnded || clock.Rate <= 0) return;
            var target = NpcInteractionTarget.Find(actor, range) ??
                         NpcInteractionTarget.Find(actor, range, hintOnly: true);
            if (!target)
            {
                Show("附近没有可交互的物品");
                return;
            }
            action = new NpcAction { kind = NpcActionKind.Interact, range = range,
                interaction = target.interaction, targetId = target.targetId };
            pending = this;
        }

        // GameClock dispatches this before NPC schedules in the same physics step.
        internal static void ResolvePending(GameClock clock)
        {
            var request = pending;
            pending = null;
            if (!request || !request.actor || !request.actor.IsPlayerControlled) return;
            try { request.Resolve(clock.Seconds); }
            catch (Exception ex) { Debug.LogException(ex, request); }
        }

        private void Resolve(double seconds)
        {
            var position = actor.Position;
            var target = NpcInteractionTarget.Find(actor, range, action.interaction, action.targetId);
            var blocked = target ? null : NpcInteractionTarget.Find(actor, range, action.interaction,
                action.targetId, hintOnly: true);
            string prompt = target ? target.Prompt(actor) : blocked ? blocked.Prompt(actor) : "目标不可用";
            bool ok = actor.TryInteract(action);
            Show(ok ? "已" + prompt : "交互失败 · " + prompt);
            Resolved?.Invoke(seconds, position, action, ok);
        }

        private void Show(string message)
        {
            feedback = message;
            until = Time.unscaledTime + 1.4f;
        }

        private void OnDestroy()
        {
            if (style != null && style.font) Destroy(style.font);
        }

        private void OnGUI()
        {
            if (PlayerInputBlock.IsBlocked || !actor || !actor.IsPlayerControlled || Event.current.type != EventType.Repaint) return;
            var target = NpcInteractionTarget.Find(actor, range);
            var hint = target ? target : NpcInteractionTarget.Find(actor, range, hintOnly: true);
            if (!hint && until <= Time.unscaledTime && actor.Inventory.Count == 0) return;
            if (style == null)
            {
                style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter };
                style.normal.textColor = Color.white;
                style.font = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC", "Arial" }, 20);
            }
            style.fontSize = Mathf.Clamp(Screen.height / 48, 14, 24);
            float h = style.fontSize + 16, y = Screen.height - h - 16;
            void Line(string message)
            {
                float width = Mathf.Min(Screen.width, style.CalcSize(new GUIContent(message)).x + 32);
                GUI.Box(new Rect((Screen.width - width) / 2, y, width, h), message, style);
                y -= h + 3;
            }
            if (hint) Line((target ? "[E]  " : "") + hint.Prompt(actor));
            if (until > Time.unscaledTime) Line(feedback);
            if (actor.Inventory.Count > 0)
                Line("持有   " + string.Join("  ·  ", actor.Inventory.Select(item => item.Label)));
        }
    }
}

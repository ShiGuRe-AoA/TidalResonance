using System;
using System.Collections;
using Cinemachine;
using UnityEngine;
using UnityEngine.UI;

namespace TidalResonance.Characters
{
    [DisallowMultipleComponent]
    public sealed class Doorway : NpcInteractionTarget
    {
        [SerializeField] private string prompt;
        [SerializeField] private Doorway destination;
        [SerializeField] private Vector2 arrivalOffset;
        [SerializeField, Min(.05f)] private float fadeSeconds = .32f;

        private IDisposable input;
        private GameClock clock;
        private GameObject overlay;
        private Image curtain;

        public override string Prompt(NpcCharacterCore actor) => prompt;

        public override bool CanUse(NpcCharacterCore actor) =>
            actor && actor.IsPlayerControlled && destination && destination.isActiveAndEnabled &&
            !PlayerInputBlock.IsBlocked && !Dialog.IsOpen && GameClock.Instance &&
            !GameClock.Instance.Paused && base.CanUse(actor);

        public override bool Use(NpcCharacterCore actor)
        {
            if (!CanUse(actor)) return false;
            input = PlayerInputBlock.Acquire();
            clock = GameClock.Instance;
            clock.Paused = true;
            clock.DayRestarted += Cancel;
            StartCoroutine(Travel(actor));
            MarkUsed(actor);
            return true;
        }

        private IEnumerator Travel(NpcCharacterCore actor)
        {
            try
            {
                overlay = new GameObject("Door transition", typeof(Canvas), typeof(GraphicRaycaster));
                var canvas = overlay.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 32750;
                curtain = new GameObject("Black", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                var rect = curtain.rectTransform;
                rect.SetParent(canvas.transform, false);
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = rect.offsetMax = Vector2.zero;
                yield return Fade(0, 1);
                // Render a fully opaque frame on both sides of the warp.
                yield return null;
                if (actor && actor.IsPlayerControlled && destination && destination.isActiveAndEnabled)
                {
                    var body = actor.GetComponent<Rigidbody2D>();
                    var old = actor.transform.position;
                    Vector2 landing = (Vector2)destination.transform.position + destination.arrivalOffset;
                    var next = new Vector3(landing.x, landing.y, old.z);
                    actor.Motor.Halt();
                    body.position = landing;
                    actor.transform.position = next;
                    Physics2D.SyncTransforms();
                    var follow = FindFirstObjectByType<PlayerCameraFollow>();
                    if (follow)
                    {
                        var rig = follow.GetComponent<CinemachineVirtualCamera>();
                        rig.OnTargetObjectWarped(actor.transform, next - old);
                        rig.PreviousStateIsValid = false;
                    }
                }
                yield return null;
                yield return null;
                yield return Fade(1, 0);
            }
            finally { Release(); }
        }

        private IEnumerator Fade(float from, float to)
        {
            float duration = Mathf.Max(.05f, fadeSeconds);
            for (float t = 0; t < duration; t += Time.unscaledDeltaTime)
            {
                curtain.color = new Color(0, 0, 0, Mathf.SmoothStep(from, to, t / duration));
                yield return null;
            }
            curtain.color = new Color(0, 0, 0, to);
        }

        protected override void OnDisable()
        {
            Cancel();
            base.OnDisable();
        }

        private void Cancel()
        {
            StopAllCoroutines();
            Release();
        }

        private void Release()
        {
            if (overlay) Destroy(overlay);
            overlay = null;
            if (clock)
            {
                clock.DayRestarted -= Cancel;
                clock.Paused = false;
            }
            clock = null;
            input?.Dispose();
            input = null;
        }
    }
}
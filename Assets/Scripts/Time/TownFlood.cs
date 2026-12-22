using System;
using Cinemachine;
using TidalResonance.Characters;
using TidalResonance.Phone;
using UnityEngine;
using UnityEngine.Tilemaps;
using UnityEngine.UI;

namespace TidalResonance
{
    // Runs before PlayerCameraFollow. The simulation can stop at midnight during a large skip.
    [DefaultExecutionOrder(-100), DisallowMultipleComponent]
    public sealed class TownFlood : MonoBehaviour
    {
        private static readonly string[] PlayOrder = { "XiaoHe", "LLM", "SiYe" };
        private const float AdvanceScale = .5f;
        private const float FollowBlendSeconds = 2.6f;
        private const float FollowDistance = 2.46f;
        // Linear and quadratic rise per unit behind the front. Keep the camera cue independent.
        internal static readonly Vector4 WaterProfile = new Vector4(.055f, .043f, 0, 0);
        private enum Stage { Idle, Approach, Follow, Cover, Reveal }
        private Stage stage;
        private GameClock clock;
        private CinemachineVirtualCamera rig;
        private Camera townCamera;
        private Material sea;
        private VFX.HeightLightCamera lighting;
        private Image curtain;
        private IDisposable input;
        private PhoneManager phone;
        private float flow, front, age, timer, farBank, startSize, endSize, zoomLimit;
        private Vector3 origin;
        private bool restarting;
        internal Transform CameraTarget { get; private set; }

        private void Start() => Bind();
        private void OnEnable() => Bind();
        private void Bind()
        {
            if (clock || !GameClock.Instance) return;
            clock = GameClock.Instance;
            rig = GetComponent<CinemachineVirtualCamera>();
            clock.Events.Resolved += Trigger;
            clock.DayRestarted += Cancel;
        }

        private void OnDisable()
        {
            if (clock)
            {
                clock.Events.Resolved -= Trigger;
                clock.DayRestarted -= Cancel;
                if (stage == Stage.Reveal) clock.Paused = false;
            }
            Cleanup();
            clock = null;
        }

        private void Cancel()
        {
            if (!restarting) Cleanup();
        }

        private void Trigger(WorldRecord record)
        {
            if (record.Id != "World.Tsunami" || record.Result != WorldResult.Executed || stage != Stage.Idle) return;
            var player = PlayerCharacterCore.ActivePlayer;
            if (!player) return;
            townCamera = Camera.main;
            if (!townCamera || !townCamera.TryGetComponent(out lighting) || !lighting.isActiveAndEnabled)
            {
                Debug.LogError("The town camera needs HeightLightCamera for the tide.", this);
                return;
            }
            var shader = Resources.Load<Shader>("TownSurge");
            if (!shader || !shader.isSupported)
            {
                Debug.LogError("Missing or unsupported TownSurge shader", this);
                return;
            }

            // Bounds come from the painted island, not the camera viewport.
            var ground = GameObject.Find("Grid/NaturalGround")?.GetComponent<Tilemap>();
            var water = GameObject.Find("Grid/Water")?.GetComponent<Tilemap>();
            float coast = water ? water.CellToWorld(water.cellBounds.min).y : -12.48f;
            front = Mathf.Min(coast, player.Position.y - 3f);
            farBank = ground ? ground.CellToWorld(ground.cellBounds.max).y : 52.16f;
            farBank = Mathf.Max(farBank, player.Position.y + 1);
            startSize = rig.m_Lens.OrthographicSize;
            endSize = Mathf.Max(startSize, 8.6f);
            zoomLimit = ZoomLimit(player.Position.y);
            flow = age = timer = 0;
            stage = Stage.Approach;
            sea = new Material(shader);
            sea.SetVector("_WaterProfile", WaterProfile);
            lighting.Surge = sea;
            Draw();
        }

        private void Draw()
        {
            // Let the breaker fan out as the camera follows it into town.
            float spread = stage == Stage.Follow ? Mathf.SmoothStep(0, 1, timer / FollowBlendSeconds)
                : stage == Stage.Cover ? 1 : 0;
            sea.SetFloat("_FoamSpread", spread);
            lighting.SurgeZoom = new VFX.HeightLightRenderer.SurgeZoom(startSize, zoomLimit,
                townCamera.aspect, stage != Stage.Approach);
            sea.SetVector("_Surge", new Vector4(front, age, flow,
                stage == Stage.Cover ? Mathf.SmoothStep(0, 1, timer / .65f) : 0));
        }

        // Same swell as the shader. It settles to the mean front before the deep section.
        internal static float Crest(float front, float x, float t) => front
            + (.26f + .09f * Mathf.Sin(t * 2.3f)) * Mathf.Sin(1.34f*x + .24f*Mathf.Sin(t))
            + .12f*Mathf.Sin(3.17f*x - .43f*t) + .055f*Mathf.Sin(8.2f*x + .9f*t);

        private void AdvanceFront(float speed, float dt)
        {
            float travel = speed * dt;
            front += travel;
            // Integrate relative travel so camera acceleration never reverses the current.
            flow += .18f * travel + .32f * dt;
            Draw();
        }

        // The northern route never opens to the full town width.
        private float ZoomLimit(float y) => y + FollowDistance >= 39 ? ShrineSize() : endSize;
        private float ShrineSize() => Mathf.Clamp(10.2f / townCamera.aspect, startSize, endSize);

        private void Submerge(Vector2 position)
        {
            input = PlayerInputBlock.Acquire();
            Dialog.Close();
            phone = FindFirstObjectByType<PhoneManager>();
            if (phone)
            {
                if (phone.flashlight) phone.flashlight.SetPower(false);
                phone.gameObject.SetActive(false);
            }
            var canvas = new GameObject("Day transition", typeof(Canvas), typeof(GraphicRaycaster)).GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32760;
            curtain = new GameObject("Black", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            var rect = curtain.rectTransform;
            rect.SetParent(canvas.transform, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            curtain.color = Color.clear;
            origin = new Vector3(position.x, position.y, 0);
            CameraTarget = new GameObject("Wave front").transform;
            CameraTarget.position = origin;
            timer = 0;
            stage = Stage.Follow;
        }

        private void Update()
        {
            if (stage == Stage.Idle || (clock.Paused && stage != Stage.Reveal)) return;
            float dt = Mathf.Min(Time.deltaTime, .075f);
            age += dt;
            timer += dt;
            if (stage == Stage.Approach)
            {
                var player = PlayerCharacterCore.ActivePlayer;
                Vector2 p = player ? player.Position : (Vector2)rig.transform.position;
                zoomLimit = ZoomLimit(p.y);
                // Fast across distant terrain, readable as it enters the player's view.
                float gap = p.y - front;
                AdvanceFront(AdvanceScale * Mathf.Clamp(gap * 1.25f, 3.6f, 28f), dt);
                // At this depth the local crest has already relaxed to the mean level.
                if (front - p.y >= FollowDistance) Submerge(p);
            }
            else if (stage == Stage.Follow)
            {
                float zoom = Mathf.SmoothStep(0, 1, timer / 1.9f);
                float speed = Mathf.Lerp(2.4f, 6.6f, zoom);
                AdvanceFront(speed * AdvanceScale, dt);
                // The painted north bank narrows around the shrine. Frame its grounds
                // without exposing the empty corners beyond the tilemap.
                float north = Mathf.SmoothStep(0, 1, (front - 29) / 10);
                float size = Mathf.Lerp(startSize, Mathf.Lerp(endSize, ShrineSize(), north), zoom);
                rig.m_Lens.OrthographicSize = size;
                float focusX = Mathf.Lerp(0, -19.5f, Mathf.SmoothStep(0, 1, (front - 13) / 26));
                float focusY = Mathf.Min(front + .12f * size, farBank - size - 1);
                CameraTarget.position = Vector3.Lerp(origin, new Vector3(focusX, focusY, 0),
                    Mathf.SmoothStep(0, 1, timer / FollowBlendSeconds));
                if (front > farBank + 2.5f && timer >= 3.1f)
                {
                    stage = Stage.Cover;
                    timer = 0;
                }
            }
            else if (stage == Stage.Cover)
            {
                Draw();
                curtain.color = new Color(0, 0, 0, Mathf.SmoothStep(0, 1, timer / .82f));
                if (timer >= 1.05f) NextMorning();
            }
            else
            {
                curtain.color = new Color(0, 0, 0, 1 - Mathf.SmoothStep(0, 1, (timer - .24f) / .9f));
                if (timer >= 1.14f)
                {
                    clock.Paused = false;
                    Cleanup();
                }
            }
        }

        private void NextMorning()
        {
            var cast = FindObjectsByType<PlayerCharacterCore>(FindObjectsSortMode.None);
            var current = PlayerCharacterCore.ActivePlayer;
            int index = current ? Array.IndexOf(PlayOrder, current.CharacterId) : -1;
            for (int step = 1; step <= PlayOrder.Length; step++)
            {
                string id = PlayOrder[(index + step) % PlayOrder.Length];
                var next = Array.Find(cast, actor => actor.isActiveAndEnabled && actor.CharacterId == id);
                if (!next) continue;
                next.SetPlayerControlled(true);
                break;
            }
            ReleaseWave();
            stage = Stage.Reveal;
            timer = 0;
            restarting = true;
            try { clock.RestartDay(); }
            finally { restarting = false; }
            clock.Paused = true;
        }

        private void ReleaseWave()
        {
            if (CameraTarget)
            {
                Destroy(CameraTarget.gameObject);
                CameraTarget = null;
                if (rig)
                {
                    rig.m_Lens.OrthographicSize = startSize;
                    rig.PreviousStateIsValid = false;
                }
            }
            if (lighting && lighting.Surge == sea)
            {
                lighting.Surge = null;
                lighting.SurgeZoom = default;
            }
            if (sea) { Destroy(sea); sea = null; }
        }

        private void Cleanup()
        {
            ReleaseWave();
            if (curtain && curtain.transform.parent) Destroy(curtain.transform.parent.gameObject);
            curtain = null;
            if (phone) phone.gameObject.SetActive(true);
            phone = null;
            input?.Dispose();
            input = null;
            stage = Stage.Idle;
        }
    }
}

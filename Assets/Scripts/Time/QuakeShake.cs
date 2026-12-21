using Cinemachine;
using TidalResonance.Characters;
using UnityEngine;

namespace TidalResonance
{
    // Additive correction leaves the follow target and the camera's damping history intact.
    public sealed class QuakeShake : CinemachineExtension
    {
        private WorldEventManager world;
        private float duration = 1.15f;
        private float amplitude;
        private bool reactionPending;
        private float elapsed = 1.15f;

        private void Start() => Bind();
        protected override void OnEnable() { base.OnEnable(); Bind(); }

        private void Bind()
        {
            if (world != null || WorldEventManager.Instance == null) return;
            world = WorldEventManager.Instance;
            world.Resolved += OnEvent;
            world.Reset += Stop;
        }

        private void OnDisable()
        {
            Stop();
            if (world == null) return;
            world.Resolved -= OnEvent;
            world.Reset -= Stop;
            world = null;
        }

        private void OnEvent(WorldRecord entry)
        {
            if (entry.Result != WorldResult.Executed) return;
            bool tsunami = entry.Id == "World.Tsunami";
            if (!tsunami && entry.Id != "World.Earthquake") return;
            duration = tsunami ? 2.1f : 1.15f;
            amplitude = tsunami ? .089f : .061f;
            elapsed = 0;
            // Wait until Update so a single clock step crossing both events can cancel this.
            reactionPending = !tsunami;
        }

        private void Stop()
        {
            elapsed = duration;
            reactionPending = false;
        }

        private static string Reaction(string id) => id switch
        {
            "XiaoHe" => "呀！地、地震了？！四叶和溜溜梅没事吧？",
            "SiYe" => "地震？！糟了……晃得这么厉害，小禾她们在哪儿？",
            "LLM" => "哇啊！怎么晃得这么厉害……快、快停下来啊！",
            _ => "啊！地震了？！怎么晃得这么厉害……"
        };

        private void Update()
        {
            if (elapsed < duration && GameClock.Instance && !GameClock.Instance.Paused)
                elapsed += Time.deltaTime;

            if (!reactionPending || Dialog.IsOpen) return;
            var player = PlayerCharacterCore.ActivePlayer;
            if (!player) return;
            reactionPending = false;
            Dialog.Show(player.CharacterId, Emotion.Afraid, Reaction(player.CharacterId));
        }

        protected override void PostPipelineStageCallback(CinemachineVirtualCameraBase vcam,
            CinemachineCore.Stage stage, ref CameraState state, float deltaTime)
        {
            if (stage != CinemachineCore.Stage.Noise || elapsed >= duration) return;
            float t = elapsed;
            float decay = 1f - t / duration;
            float strength = amplitude * state.Lens.OrthographicSize * decay * decay;
            state.PositionCorrection += strength * new Vector3(
                Mathf.Sin(76*t) + .37f * Mathf.Cos(141*t),
                Mathf.Cos(96*t) + .46f * Mathf.Sin(51*t), 0);
        }
    }
}

using System;
using UnityEngine;

namespace TidalResonance
{
    [DefaultExecutionOrder(-900), DisallowMultipleComponent]
    public sealed class GameClock : MonoBehaviour
    {
        public const int DaySeconds = 86400;
        public static GameClock Instance { get; private set; }

        [SerializeField, Min(0)] private int minTime = 28800;
        [SerializeField, Min(0)] private int maxTime = 36000;
        [SerializeField, Min(0)] private float gameSecondsPerSecond = 60;

        private double seconds;
        private bool ended;
        public int MinTime => minTime;
        public int MaxTime => maxTime;
        public double Seconds => seconds;
        public int Hour => (int)seconds / 3600;
        public int Minute => (int)seconds / 60 % 60;
        public int Second => (int)seconds % 60;
        public string CurrentTime => $"{Hour:00}:{Minute:00}:{Second:00}";
        public float NormalizedTime => Mathf.InverseLerp(minTime, maxTime, (float)seconds);
        public bool HasEnded => ended;
        public bool Paused { get; set; }
        public float Rate
        {
            get => gameSecondsPerSecond;
            set => gameSecondsPerSecond = float.IsNaN(value) || float.IsInfinity(value) ? 0 : Mathf.Max(0, value);
        }

        public event Action DayEnded;
        public event Action DayRestarted;
        internal static event Action<GameClock, double, float> Stepped;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Instance = null;
            Stepped = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (Instance) return;
            var prefab = Resources.Load<GameClock>("GameClock");
            if (prefab) Instantiate(prefab);
            else Debug.LogError("Missing Resources/GameClock.prefab");
        }

        private void OnValidate()
        {
            minTime = Mathf.Clamp(minTime, 0, DaySeconds);
            maxTime = Mathf.Clamp(maxTime, minTime, DaySeconds);
            Rate = gameSecondsPerSecond;
        }

        private void Awake()
        {
            if (Instance && Instance != this)
            {
                Debug.LogWarning("Duplicate GameClock ignored.", this);
                enabled = false;
                return;
            }
            Instance = this;
            if (!transform.parent) DontDestroyOnLoad(gameObject);
            OnValidate();
            seconds = minTime;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        public void RestartDay()
        {
            seconds = minTime;
            ended = false;
            Paused = false;
            Characters.PlayerInteraction.CancelPending();
            Characters.NpcInteractionTarget.RestartDay();
            DayRestarted?.Invoke();
        }

        private void FixedUpdate()
        {
            if (Instance != this) return;
            double previous = seconds;
            float dt = Paused || ended || Rate <= 0 ? 0 : Time.fixedDeltaTime;
            if (dt > 0) seconds = Math.Min(maxTime, seconds + Math.Round((double)dt, 8) * Rate);
            if (dt > 0) Characters.PlayerInteraction.ResolvePending(this);
            Stepped?.Invoke(this, previous, dt);
            if (!ended && dt > 0 && seconds >= maxTime)
            {
                ended = true;
                DayEnded?.Invoke();
            }
        }
    }
}

#if UNITY_EDITOR
[UnityEditor.CustomEditor(typeof(TidalResonance.GameClock))]
internal sealed class GameClockEditor : UnityEditor.Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        var clock = (TidalResonance.GameClock)target;
        if (Application.isPlaying && clock == TidalResonance.GameClock.Instance)
        {
            UnityEditor.EditorGUILayout.LabelField("当前时间", clock.CurrentTime);
            clock.Paused = UnityEditor.EditorGUILayout.Toggle("暂停时钟", clock.Paused);
        }
    }

    public override bool RequiresConstantRepaint() => Application.isPlaying;
}
#endif

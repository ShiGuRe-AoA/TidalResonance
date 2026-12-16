using TidalResonance;
using UnityEngine;
using UnityEngine.Rendering.Universal;

[DisallowMultipleComponent, RequireComponent(typeof(Light2D))]
public sealed class TimeOfDayLight2D : MonoBehaviour
{
    public const float DaySeconds = GameClock.DaySeconds;
    public float Time => GameClock.Instance ? (float)GameClock.Instance.Seconds : 0f;

    [Tooltip("横轴 0 到 1 对应 GameClock 的 MinTime 至 MaxTime")]
    public AnimationCurve intensityCurve = AnimationCurve.Linear(0f, 1f, 1f, 1f);
    public Gradient colorGradient = new Gradient();
    private Light2D lightSource;

    private void Reset()
    {
        var source = GetComponent<Light2D>();
        float initial = Mathf.Clamp01(source.intensity);
        intensityCurve = AnimationCurve.Linear(0f, initial, 1f, initial);
        var color = source.color;
        colorGradient.SetKeys(
            new[] { new GradientColorKey(color, 0f), new GradientColorKey(color, 1f) },
            new[] { new GradientAlphaKey(color.a, 0f), new GradientAlphaKey(color.a, 1f) });
    }

    private void OnEnable() => Apply();
    private void LateUpdate() => Apply();

    public void Apply()
    {
        var clock = GameClock.Instance;
        if (!clock || (!lightSource && !TryGetComponent(out lightSource))) return;
        float t = clock.NormalizedTime;
        float intensity = Mathf.Clamp01(intensityCurve.Evaluate(t));
        Color color = colorGradient.Evaluate(t);
        if (lightSource.intensity != intensity) lightSource.intensity = intensity;
        if (lightSource.color != color) lightSource.color = color;
    }
}

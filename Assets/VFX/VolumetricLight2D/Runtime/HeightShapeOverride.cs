using UnityEngine;

namespace TidalResonance.VFX
{
    [DisallowMultipleComponent, AddComponentMenu("Tidal Resonance/Height Shape Override")]
    public sealed class HeightShapeOverride : MonoBehaviour
    {
        [Tooltip("覆盖当前物体及其子物体的投影分类。Auto 使用资源配置和自动分类。")]
        public LightShape shape;
        [Tooltip("可选接地点，用于悬空或上下移动的物件。")]
        public Transform ground;
    }
}

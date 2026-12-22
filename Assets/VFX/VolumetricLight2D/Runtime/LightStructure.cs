using System;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine;

namespace TidalResonance.VFX
{
    public enum LightShape
    {
        Auto = 0, Roof = 1, Tree = 2, Rock = 3, Upright = 4, Ignore = 5, Fixture = 6,
        Openwork = 7, Low = 8, Deck = 9
    }

    internal static class LightStructure
    {
#if UNITY_EDITOR
        internal static float BuildingDetail { get; private set; } = .45f;
        internal static event Action DetailChanged;
        private static readonly GUIContent DetailLabel = new GUIContent("建筑细节法线强度",
            "根据砖缝、瓦片等局部纹理调整受光。0 保留原始结构法线，不改变高度和投影。两个预览窗口共用。");

        internal static void DrawBuildingDetail()
        {
            float value = EditorGUILayout.Slider(DetailLabel, BuildingDetail, 0, 1);
            SetBuildingDetail(value);
        }

        internal static void SetBuildingDetail(float value)
        {
            if (value == BuildingDetail) return;
            BuildingDetail = value;
            DetailChanged?.Invoke();
        }

        internal static string Key(Sprite sprite)
        {
            if (!sprite || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(sprite, out string guid, out long id)
                || string.IsNullOrEmpty(guid)) return null;
            return "sprite_" + guid + "_" + id;
        }

#endif

        // Temporary CL_Town artwork. Both sheets also contain interiors and props.
        // Match whole sprites by GUID and local ID.
        internal static bool IsDemoBuilding(string key)
        {
            const string houses = "sprite_15b367e11a2553d4c963cbcd75b9b8db_";
            switch (key)
            {
                case houses + "21300054":    // CLT_Houses_27
                case houses + "21300056":    // CLT_Houses_28
                case DemoFlatRoof.ClockTower:
                case DemoFlatRoof.Shop:
                    return true;
                default:
                    return false;
            }
        }
    }
}

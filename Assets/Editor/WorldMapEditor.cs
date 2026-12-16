using System.IO;
using TidalResonance.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

namespace TidalResonance.Editor
{
    [CustomEditor(typeof(WorldMap))]
    public sealed class WorldMapEditor : UnityEditor.Editor
    {
        private GridSample preview;
        private Vector3[] lines;
        private string report;
        private bool failed;

        public override void OnInspectorGUI()
        {
            var map = (WorldMap)target;
            if (DrawDefaultInspector()) ClearPreview();
            EditorGUILayout.HelpBox("Navigation Grid 仅提供采样精度。蓝框内采集 SceneObjects 层的静态 Collider2D，忽略触发器。红色表示阻挡格。修改布局后请重新烘焙。", MessageType.Info);
            bool sceneObject = map.gameObject.scene.IsValid() && !EditorUtility.IsPersistent(map)
                && PrefabStageUtility.GetPrefabStage(map.gameObject) == null;
            using (new EditorGUI.DisabledScope(!sceneObject || !map.Surface || Application.isPlaying))
            {
                if (GUILayout.Button("预览碰撞采样")) Preview(map, map.ScanGrid());
                if (GUILayout.Button("Bake 2D NavMesh"))
                {
                    var scene = map.gameObject.scene;
                    string folder = Path.GetDirectoryName(scene.path)?.Replace('\\','/');
                    if (string.IsNullOrEmpty(folder)) folder = "Assets";
                    string path = $"{folder}/{scene.name}-{map.name}-Grid2D.asset";
                    Bake(map, path);
                }
                using (new EditorGUI.DisabledScope(!map.HasGridBake))
                {
                    if (GUILayout.Button("解除烘焙引用（保留资产）"))
                    {
                        Assign(map, null);
                        ClearPreview();
                    }
                }
            }
            if (preview != null && GUILayout.Button("隐藏采样预览")) ClearPreview();
            if (!string.IsNullOrEmpty(report))
                EditorGUILayout.HelpBox(report, failed ? MessageType.Warning : MessageType.Info);
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField("当前网格", map.Data, typeof(NavMeshData), false);
        }

        private void Preview(WorldMap map, GridSample sample)
        {
            preview = sample;
            failed = sample.Error != null || sample.Open.Count == 0;
            report = sample.ToString();
            lines = new Vector3[sample.Blocked.Count * 2];
            for (int i = 0; i < sample.Blocked.Count; i++)
            {
                var center = (Vector3)sample.Blocked[i];
                center.z = map.Surface.transform.position.z;
                var half = Vector3.right * sample.CellSize.x * .49f;
                lines[2 * i] = center - half;
                lines[2 * i + 1] = center + half;
            }
            SceneView.RepaintAll();
        }

        private void ClearPreview()
        {
            preview = null;
            lines = null;
            report = null;
            SceneView.RepaintAll();
        }

        private void OnSceneGUI()
        {
            var map = (WorldMap)target;
            if (!map.Surface) return;
            var area = map.SampleArea;
            using (new Handles.DrawingScope(Color.cyan))
                Handles.DrawWireCube(new Vector3(area.center.x, area.center.y, map.Surface.transform.position.z), area.size);
            if (lines == null || lines.Length == 0) return;
            using (new Handles.DrawingScope(Color.red)) Handles.DrawLines(lines);
        }

        private static void Assign(WorldMap map, NavMeshData data)
        {
            Undo.RecordObjects(new Object[] { map, map.Surface }, "Assign 2D NavMesh");
            map.SetGridBake(data);
            foreach (Object obj in new Object[] { map, map.Surface })
            {
                if (PrefabUtility.IsPartOfPrefabInstance(obj))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(obj);
                EditorUtility.SetDirty(obj);
            }
            EditorSceneManager.MarkSceneDirty(map.gameObject.scene);
        }

        internal void Bake(WorldMap map, string path)
        {
            var data = map.BuildGridPreview(out var sample);
            Preview(map, sample);
            if (!data)
            {
                failed = true;
                report += "\n未生成新网格，保留原结果。";
                return;
            }

            // Inspect the candidate without replacing any active surface on failure.
            int before = NavMesh.CalculateTriangulation().indices.Length;
            var frame = map.Surface.transform;
            var probe = NavMesh.AddNavMeshData(data, frame.position, frame.rotation);
            int triangles;
            try { triangles = (NavMesh.CalculateTriangulation().indices.Length - before) / 3; }
            finally { if (probe.valid) probe.Remove(); }
            if (triangles <= 0)
            {
                DestroyImmediate(data);
                failed = true;
                report += "\n无可通行三角形，请检查代理半径及最小区域。保留原结果。";
                return;
            }

            path = AssetDatabase.GenerateUniqueAssetPath(path);
            data.name = Path.GetFileNameWithoutExtension(path);
            AssetDatabase.CreateAsset(data, path);
            if (!AssetDatabase.Contains(data)) { failed = true; report += "\n资产创建失败。"; return; }
            Assign(map, data);
            report += $"\n已生成 {triangles} 个三角形。请保存场景引用。\n{path}";
            Debug.Log(report, map);
        }
    }
}

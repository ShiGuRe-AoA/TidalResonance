using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace TidalResonance.Editor
{
    [CustomEditor(typeof(DialogTable))]
    public sealed class DialogTableEditor : UnityEditor.Editor
    {
        private string search = string.Empty;

        [MenuItem("Tools/Tidal Resonance/对话配置表")]
        private static void SelectTable()
        {
            Selection.activeObject = Resources.Load<DialogTable>("DialogTable");
            EditorGUIUtility.PingObject(Selection.activeObject);
        }

        private bool Matches(string value) =>
            (value ?? string.Empty).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var rows = serializedObject.FindProperty("lines");
            EditorGUILayout.HelpBox("勾选当前主角后，优先使用 IDKey.角色ID 对应的条目。未勾选且角色 ID 留空时显示旁白。每秒字数填 0 沿用窗口设置。", MessageType.Info);
            search = EditorGUILayout.TextField("搜索 Key / 角色 / 正文", search);
            if (GUILayout.Button("新增对话"))
            {
                search = string.Empty;
                rows.arraySize++;
                var added = rows.GetArrayElementAtIndex(rows.arraySize - 1);
                foreach (string field in new[] { "idKey", "characterId", "text" })
                    added.FindPropertyRelative(field).stringValue = string.Empty;
                added.FindPropertyRelative("emotion").intValue = 0;
                added.FindPropertyRelative("illustration").objectReferenceValue = null;
                added.FindPropertyRelative("currentPlayer").boolValue = false;
                added.FindPropertyRelative("charactersPerSecond").floatValue = 0;
                added.isExpanded = true;
            }

            var keys = new HashSet<string>(StringComparer.Ordinal);
            var duplicates = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rows.arraySize; i++)
            {
                string key = rows.GetArrayElementAtIndex(i).FindPropertyRelative("idKey").stringValue.Trim();
                if (!keys.Add(key)) duplicates.Add(key);
            }

            int remove = -1;
            string play = null;
            for (int i = 0; i < rows.arraySize; i++)
            {
                var row = rows.GetArrayElementAtIndex(i);
                var key = row.FindPropertyRelative("idKey");
                var actor = row.FindPropertyRelative("characterId");
                var body = row.FindPropertyRelative("text");
                var current = row.FindPropertyRelative("currentPlayer");
                string id = key.stringValue.Trim();
                string speaker = current.boolValue ? "当前主角" : string.IsNullOrWhiteSpace(actor.stringValue) ? "旁白" : actor.stringValue;
                if (!Matches(id) && !Matches(speaker) && !Matches(body.stringValue)) continue;
                bool invalid = id.Length == 0 || duplicates.Contains(id);

                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    row.isExpanded = EditorGUILayout.Foldout(row.isExpanded,
                        id.Length == 0 ? "新对话" : id + "    ·    " + speaker, true);
                    if (invalid) EditorGUILayout.HelpBox(id.Length == 0 ? "请填写 IDKey" : "IDKey 重复", MessageType.Error);
                    if (!row.isExpanded)
                    {
                        EditorGUILayout.LabelField(body.stringValue, EditorStyles.wordWrappedLabel);
                        continue;
                    }
                    EditorGUILayout.PropertyField(key, new GUIContent("IDKey"));
                    EditorGUILayout.PropertyField(current, new GUIContent("当前主角"));
                    if (!current.boolValue) EditorGUILayout.PropertyField(actor, new GUIContent("角色 ID"));
                    EditorGUILayout.PropertyField(row.FindPropertyRelative("emotion"), new GUIContent("情绪"));
                    EditorGUILayout.PropertyField(body, new GUIContent("正文"));
                    EditorGUILayout.PropertyField(row.FindPropertyRelative("illustration"), new GUIContent("插图"));
                    EditorGUILayout.PropertyField(row.FindPropertyRelative("charactersPerSecond"), new GUIContent("每秒字数"));
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("复制 Key")) EditorGUIUtility.systemCopyBuffer = id;
                        using (new EditorGUI.DisabledScope(invalid || !Application.isPlaying || Dialog.IsOpen))
                            if (GUILayout.Button("试播")) play = id;
                        if (GUILayout.Button("删除") && EditorUtility.DisplayDialog("删除对话", id, "删除", "取消"))
                            remove = i;
                    }
                }
            }
            if (remove >= 0) rows.DeleteArrayElementAtIndex(remove);
            serializedObject.ApplyModifiedProperties();
            if (play != null) Dialog.ShowByKey(play);
        }
    }
}

using UnityEditor;
using UnityEngine;
using TidalResonance.Phone;

namespace TidalResonance.Editor
{
    [CustomEditor(typeof(PhoneManager))]
    public sealed class PhoneManagerEditor : UnityEditor.Editor
    {
        private PhoneManager phone;
        private AnimationClip clip;
        private double started;
        private bool closing;

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var manager = (PhoneManager)target;
            bool playing = Application.IsPlaying(manager);
            bool asset = EditorUtility.IsPersistent(manager);
            if (asset)
                EditorGUILayout.HelpBox("请在预制体模式或场景实例上操作。", MessageType.Info);

            using (new EditorGUI.DisabledScope(asset || phone || manager.IsTransitioning ||
                !manager.transitions || !manager.blackout || !manager.transitions.GetClip("Phone") ||
                (playing && !manager.isActiveAndEnabled)))
            {
                if (GUILayout.Button("熄屏并收起手机"))
                {
                    if (playing) manager.Close();
                    else Preview(manager, true);
                }
                if (GUILayout.Button("展开并点亮手机"))
                {
                    if (playing) manager.Open();
                    else Preview(manager, false);
                }
            }
        }

        private void Preview(PhoneManager manager, bool close)
        {
            phone = manager;
            closing = close;
            clip = manager.transitions.GetClip("Phone");
            Undo.RegisterCompleteObjectUndo(new Object[] { manager.transform, manager.blackout },
                close ? "收起手机" : "展开手机");
            started = EditorApplication.timeSinceStartup;
            EditorApplication.update += Tick;
            Undo.undoRedoPerformed += Cancel;
        }

        private void Tick()
        {
            if (!phone || !clip || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Cancel();
                return;
            }
            float elapsed = Mathf.Min(clip.length, (float)(EditorApplication.timeSinceStartup - started));
            clip.SampleAnimation(phone.gameObject, closing ? clip.length - elapsed : elapsed);
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
            if (elapsed < clip.length) return;

            foreach (Object obj in new Object[] { phone.transform, phone.blackout })
            {
                if (PrefabUtility.IsPartOfPrefabInstance(obj))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(obj);
                EditorUtility.SetDirty(obj);
            }
            Cancel();
            Repaint();
        }

        private void Cancel()
        {
            EditorApplication.update -= Tick;
            Undo.undoRedoPerformed -= Cancel;
            phone = null;
        }

        private void OnDisable()
        {
            if (phone && clip)
            {
                started -= clip.length;
                Tick();
            }
            Cancel();
        }
    }
}

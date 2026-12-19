using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;
using Object = UnityEngine.Object;

using TidalResonance.VFX;

namespace TidalResonance.Editor
{

    internal static class PreviewMapCoverage
    {
        internal static readonly MapCoverage Shared = new MapCoverage();
        private static int users;
        internal static void Acquire()
        {
            if (++users != 1) return;
            Shared.shader = AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath);
            Shared.hidden = go => SceneVisibilityManager.instance.IsHidden(go);
            Invalidate();
            EditorApplication.hierarchyChanged += Invalidate;
            EditorApplication.projectChanged += Invalidate;
            Undo.undoRedoPerformed += Invalidate;
            SceneVisibilityManager.visibilityChanged += Invalidate;
            Tilemap.tilemapTileChanged += TilesChanged;
            ObjectChangeEvents.changesPublished += ObjectsChanged;
        }

        internal static void Release()
        {
            if (--users != 0) return;
            EditorApplication.hierarchyChanged -= Invalidate;
            EditorApplication.projectChanged -= Invalidate;
            Undo.undoRedoPerformed -= Invalidate;
            SceneVisibilityManager.visibilityChanged -= Invalidate;
            Tilemap.tilemapTileChanged -= TilesChanged;
            ObjectChangeEvents.changesPublished -= ObjectsChanged;
            Shared.Dispose();
        }

        private static void Invalidate() => Shared.Invalidate();
        private static void TilesChanged(Tilemap map, Tilemap.SyncTile[] tiles) => Invalidate();

        private static void ObjectsChanged(ref ObjectChangeEventStream stream)
        {
            for (int i = 0; i < stream.length; i++)
            {
                if (stream.GetEventType(i) != ObjectChangeKind.ChangeGameObjectOrComponentProperties) continue;
                stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var change);
                if (!change.scene.IsValid()) continue;
                var target = EditorUtility.InstanceIDToObject(change.instanceId);
                if (target is Tilemap || target is TilemapRenderer || target is Grid ||
                    (target is Transform t && t.GetComponentInChildren<Tilemap>(true)))
                {
                    Invalidate();
                    break;
                }
            }
        }
    }
}

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Tilemaps;

namespace TidalResonance
{
    [ExecuteAlways, DefaultExecutionOrder(10000), DisallowMultipleComponent]
    public sealed class ShoreWater : MonoBehaviour
    {
        [Tooltip("Optional water material. Defaults to Resources/ShoreWater.")]
        public Material waterMaterial;
        [Tooltip("Optional shoreline for background sampling. Sprite reflections use the water level in the material.")]
        public Transform shoreline;
        public float shoreOffset;
        public Renderer[] excludeFromReflection = new Renderer[0];
        static readonly List<Renderer> hidden = new List<Renderer>();
        Renderer surface;
        Material original, instance;
        // Match the untinted tile mask used by the reflection shader.
        internal float TileWaterMask => instance && (!shoreline || shoreline == transform)
            ? instance.GetFloat("_BlueTileMask") : 0;
        Tilemap map;
        readonly ShoreGrid grid = new ShoreGrid();
        bool dirty;
        static readonly List<ShoreWater> active = new List<ShoreWater>();
        static Camera capture;
        static VFX.HeightLightCamera lightCamera;
        static RenderTexture target;

        MaterialPropertyBlock previous, preview;
        internal static void Dispose(Object value)
        {
            if (!value) return;
            if (Application.isPlaying) Destroy(value);
            else DestroyImmediate(value);
        }

#if UNITY_EDITOR
        static double nextPreview;
        static void Preview()
        {
            if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode || active.Count == 0) return;
            var view = UnityEditor.SceneView.lastActiveSceneView;
            double now = UnityEditor.EditorApplication.timeSinceStartup;
            if (!view || !view.in2DMode || now < nextPreview) return;
            nextPreview = now + .1;
            foreach (var water in active) water.UpdateBank();
            Prepare(view.camera);
            if (!capture || !capture.enabled) return;
            capture.enabled = false;
            try { capture.Render(); }
            finally { RestoreGround(); Shader.SetGlobalFloat("_TidalCapturing", 0); }
            view.Repaint();
        }
#endif
        void OnEnable()
        {
            surface = GetComponent<Renderer>();
            original = surface ? surface.sharedMaterial : null;
            var mat = waterMaterial ? waterMaterial :
                original && original.shader.name == "TidalResonance/ShoreWater" ?
                original : Resources.Load<Material>("ShoreWater");
            if (!surface || !mat)
            {
                Debug.LogError("ShoreWater requires a Renderer and water material.", this);
                enabled = false;
                return;
            }
            instance = new Material(mat) { hideFlags = HideFlags.DontSave };
            if (surface is MeshRenderer && original && original.mainTexture)
                instance.mainTexture = original.mainTexture;
            if (Application.isPlaying) surface.sharedMaterial = instance;
            else
            {
                previous = new MaterialPropertyBlock();
                preview = new MaterialPropertyBlock();
                surface.GetPropertyBlock(previous);
                surface.GetPropertyBlock(preview);
#if UNITY_EDITOR
                if (active.Count == 0) UnityEditor.EditorApplication.update += Preview;
#endif
            }
            map = GetComponent<Tilemap>();
            dirty = true;
            if (map) Tilemap.tilemapTileChanged += Changed;
            if (active.Count == 0)
            {
                RenderPipelineManager.beginCameraRendering += Begin;
                RenderPipelineManager.endCameraRendering += Finish;
            }
            active.Add(this);
        }

        void Changed(Tilemap tilemap, Tilemap.SyncTile[] changes)
        {
            if (tilemap == map) dirty = true;
        }

        void LateUpdate()
        {
            if (!Application.isPlaying) return;
            UpdateBank();
            if (active[0] == this) Prepare(Camera.main);
        }

        void UpdateBank()
        {
            var marker = shoreline == transform ? null : shoreline;
            if (map && !marker && dirty)
            {
                grid.Rebuild(map);
                dirty = false;
            }
            grid.enabled = map && !marker && grid.rows;
            instance.SetFloat("_Grid", grid.enabled ? 1 : 0);
            instance.SetFloat("_Bank", shoreOffset + (marker ? marker.position.y :
                grid.enabled ? 0 : surface.bounds.max.y));
            if (grid.enabled)
            {
                grid.UpdateArea(map);
                instance.SetTexture("_Rows", grid.rows);
                instance.SetVector("_Area", grid.area);
                instance.SetFloat("_StepY", grid.step.y);
            }
            if (!Application.isPlaying && preview != null)
            {
                preview.SetFloat("_Grid", grid.enabled ? 1 : 0);
                preview.SetFloat("_Bank", instance.GetFloat("_Bank"));
                if (grid.enabled)
                {
                    preview.SetTexture("_Rows", grid.rows);
                    preview.SetVector("_Area", grid.area);
                    preview.SetFloat("_StepY", grid.step.y);
                }
                surface.SetPropertyBlock(preview);
            }
        }

        // One offscreen pass shared by all XY water surfaces. Never change physics layers.
        static void Prepare(Camera source)
        {
            Shader.SetGlobalTexture("_TidalScene", Texture2D.blackTexture);
            Shader.SetGlobalFloat("_TidalReady", 0);
            if (capture) capture.enabled = false;
            if (!source || !source.orthographic || (Application.isPlaying && !source.isActiveAndEnabled)) return;
            source.TryGetComponent(out lightCamera);
            var planes = GeometryUtility.CalculateFrustumPlanes(source);
            foreach (var water in active)
                if (water.surface.enabled && GeometryUtility.TestPlanesAABB(planes, water.surface.bounds))
                {
                    RenderBank(source);
                    break;
                }
        }

        static void RenderBank(Camera source)
        {
            if (!capture)
            {
                var go = new GameObject("Shore capture") { hideFlags = HideFlags.HideAndDontSave };
                if (Application.isPlaying) DontDestroyOnLoad(go);
                capture = go.AddComponent<Camera>();
            }
            // Include extra space above the viewport for banks just outside the frame.
            float span = source.orthographicSize * 2;
            float width = span * source.aspect;
            float extra = 0;
            foreach (var water in active)
                extra = Mathf.Max(extra, water.instance.GetFloat("_Reach") * water.instance.GetFloat("_BankScale"));
            extra = Mathf.Min(extra * 2, span * 2);
            int w = Mathf.Max(1, Mathf.CeilToInt(source.pixelWidth * .65f));
            int h = Mathf.Max(1, Mathf.CeilToInt(source.pixelHeight * .65f * (1 + extra / span)));
            if (!target || target.width != w || target.height != h)
            {
                ReleaseTarget();
                target = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32)
                    { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            }
            var pos = source.transform.position + Vector3.up * (extra * .5f);
            capture.transform.SetPositionAndRotation(pos, Quaternion.identity);
            capture.orthographic = true;
            capture.orthographicSize = (span + extra) * .5f;
            capture.aspect = width / (span + extra);
            capture.nearClipPlane = source.nearClipPlane;
            capture.farClipPlane = source.farClipPlane;
            capture.cullingMask = source.cullingMask & ~(1 << 5);
            capture.clearFlags = CameraClearFlags.SolidColor;
            capture.backgroundColor = Color.clear;
            capture.depth = source.depth - 1;
            capture.targetTexture = target;
            capture.enabled = true;
            Shader.SetGlobalVector("_TidalView", new Vector4(pos.x, source.transform.position.y, width, span));
            Shader.SetGlobalVector("_TidalRect", new Vector4(pos.x, pos.y, width, span + extra));
        }

        static void Begin(ScriptableRenderContext context, Camera cam)
        {
            RestoreGround();
            Shader.SetGlobalFloat("_TidalCapturing", cam == capture ? 1 : 0);
            if (cam != capture) return;
            foreach (var water in active)
            foreach (var item in water.excludeFromReflection)
            {
                if (!item || item.forceRenderingOff) continue;
                hidden.Add(item);
                item.forceRenderingOff = true;
            }
            var geometry = lightCamera ? lightCamera.WaterGeometry : null;
            foreach (var water in active) water.grid.Collect(cam, water.surface, geometry);
            foreach (var water in active) water.grid.HideSprites(hidden);
        }

        static void RestoreGround()
        {
            foreach (var item in hidden)
                if (item) item.forceRenderingOff = false;
            hidden.Clear();
        }

        static void Finish(ScriptableRenderContext context, Camera cam)
        {
            if (cam != capture) return;
            RestoreGround();
            Shader.SetGlobalFloat("_TidalCapturing", 0);
            foreach (var water in active)
            {
                water.grid.Project(cam, water.surface.sharedMaterial, water.preview);
                if (water.preview != null) water.surface.SetPropertyBlock(water.preview);
            }
            Shader.SetGlobalTexture("_TidalScene", target);
            Shader.SetGlobalFloat("_TidalReady", 1);
        }

        static void ReleaseTarget()
        {
            if (capture) capture.targetTexture = null;
            Dispose(target);
        }

        void OnDisable()
        {
            Tilemap.tilemapTileChanged -= Changed;
            if (surface && previous != null) surface.SetPropertyBlock(previous);
            previous = preview = null;
            if (surface && instance && surface.sharedMaterial == instance) surface.sharedMaterial = original;
            Dispose(instance);
            grid.Release();
            if (!active.Remove(this) || active.Count > 0) return;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= Preview;
#endif
            RenderPipelineManager.beginCameraRendering -= Begin;
            RenderPipelineManager.endCameraRendering -= Finish;
            RestoreGround();
            Shader.SetGlobalFloat("_TidalCapturing", 0);
            Shader.SetGlobalFloat("_TidalReady", 0);
            Shader.SetGlobalTexture("_TidalScene", Texture2D.blackTexture);
            ReleaseTarget();
            if (capture) Dispose(capture.gameObject);
            capture = null;
            lightCamera = null;
            target = null;
        }
    }
}

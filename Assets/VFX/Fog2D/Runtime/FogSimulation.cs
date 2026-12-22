using UnityEngine.Rendering;
using UnityEngine;

namespace TidalResonance.VFX
{
    // The simulation lives in a padded world rectangle. No camera state enters Step.
    internal sealed class FogSimulation : System.IDisposable, IFogDensity
    {
        internal const string ShaderPath = "Assets/VFX/Fog2D/Runtime/Shaders/FogPreview.shader";
        private readonly Shader shader;
        private readonly MapCoverage coverage;
        private static readonly int FogCopy = Shader.PropertyToID("_TidalFogBackground");

        internal FogSimulation(Shader shader, MapCoverage coverage, FogNoise noise)
        {
            this.noise = noise;
            this.shader = shader;
            this.coverage = coverage;
        }

        private const float Padding = 2;
        private readonly Vector4[] edges = new Vector4[FogPolygon.Limit];
        private readonly FogNoise noise;
        private RenderTexture mask;
        private Texture2D edgeCurves;
        private FogCategory curveSource;
        private int curveRevision;
        private int edgeCount;
        private float fadeWidth;
        private Material material;
        private RenderTexture current, next;
        private Rect domain;
        private float wind, phase;
        private Vector2 travel;
        internal bool NeedsSeed { get; set; } = true;
        internal bool Ready => current && current.IsCreated() && material;
        internal string Error { get; private set; }

        private static Vector2 Direction(float angle)
        {
            float a = angle * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(a), Mathf.Sin(a));
        }

        private static Vector4 Frame(Rect r) => new Vector4(r.x, r.y, r.width, r.height);

        private bool Prepare(Rect area)
        {
            if (!material)
            {
                if (!shader || !shader.isSupported)
                {
                    Error = "雾效着色器不可用，请检查 Console 和 " + ShaderPath;
                    return false;
                }
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                if (!noise.Bind(material))
                {
                    VfxResources.Release(material);
                    material = null;
                    Error = "缺少雾效烘焙纹理，请检查 Assets/Resources/FogNoise";
                    return false;
                }
            }

            if (domain != area || !current || !next || !current.IsCreated() || !next.IsCreated())
            {
                domain = area;
                NeedsSeed = true;
                float scale = Mathf.Min(24, 768 / Mathf.Max(domain.width, domain.height));
                int w = Mathf.Max(32, Mathf.CeilToInt(domain.width * scale));
                int h = Mathf.Max(32, Mathf.CeilToInt(domain.height * scale));
                if (!current || !next || current.width != w || current.height != h)
                {
                    VfxResources.Release(current);
                    VfxResources.Release(next);
                    current = Buffer(w, h);
                    next = Buffer(w, h);
                }
                if (!current.Create() || !next.Create())
                {
                    Error = "无法分配雾场纹理";
                    return false;
                }
            }
            Error = null;
            return true;
        }

        private static RenderTexture Buffer(int width, int height)
        {
            return new RenderTexture(width, height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave, name = "Fog world history"
            };
        }

        // Both multipliers share a linear lookup, including exact samples at 0, .5 and 1.
        private void BindEdge(FogCategory category)
        {
            var range = category.breakupRange;
            material.SetVector("_BreakupRange", new Vector4(range.x, range.y, 0, 0));
            if (edgeCurves && curveSource == category && curveRevision == category.edgeRevision) return;

            const int samples = 129;
            if (!edgeCurves)
            {
                edgeCurves = new Texture2D(samples, 1, TextureFormat.RGBA32, false, true)
                {
                    filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave, name = "Fog edge curves"
                };
            }
            var pixels = edgeCurves.GetRawTextureData<Color32>();
            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / (samples - 1);
                pixels[i] = new Color(Mathf.Clamp01(category.edgeDensity.Evaluate(t)),
                    Mathf.Clamp01(category.edgeCoverage.Evaluate(t)), 0, 1);
            }
            edgeCurves.Apply(false);
            material.SetTexture("_EdgeCurves", edgeCurves);
            curveSource = category;
            curveRevision = category.edgeRevision;
        }

        private void UpdateMask(FogPolygon polygon, float border)
        {
            var points = polygon.vertices;
            bool dirty = edgeCount != points.Count || fadeWidth != border;
            edgeCount = points.Count;
            fadeWidth = border;
            for (int i = 0; i < points.Count; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Count];
                var edge = new Vector4(a.x, a.y, b.x, b.y);
                dirty |= !edges[i].Equals(edge);
                edges[i] = edge;
            }
            if (!mask || !mask.IsCreated() || mask.width != current.width || mask.height != current.height)
            {
                VfxResources.Release(mask);
                mask = new RenderTexture(current.width, current.height, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear)
                {
                    filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave, name = "Fog polygon mask"
                };
                dirty = true;
            }
            if (!dirty) return;
            material.SetVectorArray("_Edges", edges);
            material.SetInt("_EdgeCount", edgeCount);
            var previous = RenderTexture.active;
            try { Graphics.Blit(Texture2D.blackTexture, mask, material, 2); }
            finally { RenderTexture.active = previous; }
            material.SetTexture("_RegionMask", mask);
        }

        internal void Step(FogPolygon polygon, FogCategory p, FogVariant variant, float progress, float dt)
        {
            if (!Prepare(polygon.Bounds(p.border + Padding))) return;
            Vector2 velocity = Direction(p.angle) * (.95f * p.speed);
            Vector2 axis = Direction(p.heading);
            travel += dt * velocity;
            wind += dt * 1.9f * p.wind;
            phase += dt * p.evolution;
            material.SetVector("_Domain", Frame(domain));
            material.SetVector("_Shape", new Vector4(p.eddy * 10, p.stretch, p.power, p.detail));
            material.SetVector("_Motion", new Vector4(axis.x, axis.y, wind, phase));
            material.SetVector("_Wind", new Vector4(velocity.x, velocity.y, travel.x, travel.y));
            material.SetVector("_Mist", new Vector4(p.size, p.retention, p.Bend, p.incoming));
            material.SetFloat("_HorizontalStretch", Mathf.Clamp(p.horizontalStretch, 1, 8));
            material.SetVector("_Weather", new Vector4(progress, p.patchSize, p.variation, p.border));
            BindEdge(p);
            float refraction = Mathf.Clamp(p.refraction, .01f, .10f);
            material.SetVector("_Appearance", new Vector4(variant.density, variant.coverage, p.softness, refraction * 1.6f));
            material.SetColor("_FogTint", variant.tint);
            UpdateMask(polygon, p.border);
            if (!NeedsSeed && dt <= 0) return;
            material.SetFloat("_Step", dt);
            material.SetFloat("_Seed", NeedsSeed ? 1 : 0);
            var previous = RenderTexture.active;
            try
            {
                Graphics.Blit(NeedsSeed ? Texture2D.blackTexture : (Texture)current, next, material, 0);
                (current, next) = (next, current);
                NeedsSeed = false;
            }
            finally { RenderTexture.active = previous; }
        }

        internal bool Covers(Rect viewport) => Ready && viewport.Overlaps(domain);

        // Use the density debug pass so region falloff, history and coverage stay identical.
        public void DrawDensity(Rect viewport, RenderTexture target) => DrawDensity(viewport, target, false);

        internal void DrawDensity(Rect viewport, RenderTexture target, bool blend)
        {
            material.SetVector("_Viewport", Frame(viewport));
            material.SetInt("_View", 1);
            material.SetTexture("_Cloud", current);
            Graphics.Blit(Texture2D.blackTexture, target, material, blend ? 3 : 1);
        }

        private void BindComposite(Rect viewport, int view)
        {
            if (view == 0) coverage.Bind(material, viewport);
            material.SetVector("_Viewport", Frame(viewport));
            material.SetInt("_View", view);
            material.SetTexture("_Cloud", current);
        }

        internal void Composite(CommandBuffer cmd, RenderTargetIdentifier target, RenderTextureDescriptor desc, Rect viewport)
        {
            if (!Covers(viewport)) return;
            BindComposite(viewport, 0);
            desc.depthBufferBits = 0;
            desc.msaaSamples = 1;
            desc.bindMS = false;
            cmd.GetTemporaryRT(FogCopy, desc, FilterMode.Bilinear);
            cmd.Blit(target, FogCopy);
            cmd.Blit(FogCopy, target, material, 1);
            cmd.ReleaseTemporaryRT(FogCopy);
        }

        internal void Composite(RenderTexture target, Rect viewport, int view)
        {
            if (!Ready || !target || (view == 0 && !viewport.Overlaps(domain))) return;
            BindComposite(viewport, view);
            var desc = target.descriptor;
            desc.depthBufferBits = 0;
            desc.msaaSamples = 1;
            desc.bindMS = false;
            var previous = RenderTexture.active;
            var copy = RenderTexture.GetTemporary(desc);
            try
            {
                Graphics.Blit(target, copy);
                Graphics.Blit(copy, target, material, 1);
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(copy);
            }
        }

        public void Dispose()
        {
            VfxResources.Release(current);
            VfxResources.Release(next);
            VfxResources.Release(material);
            VfxResources.Release(edgeCurves);
            VfxResources.Release(mask);
        }
    }
}

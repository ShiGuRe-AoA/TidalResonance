using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace TidalResonance.VFX
{
    internal sealed partial class HeightLightRenderer
    {
        internal struct PointPlacement
        {
            internal HeightPointLight lamp;
            internal Vector2 center;
            internal float groundY, height, supportLimit;
            internal int owner;
            internal bool automatic;

            // The glow stays at the artist's anchor even when vertical gain
            // changes the projection of the physical light volume.
            internal Vector2 Span
            {
                get
                {
                    float radius = Mathf.Max(.01f, lamp.radius);
                    float offset = Mathf.Abs(groundY + height - center.y);
                    return Vector2.Max(new Vector2(radius, radius * 1.415f + offset),
                        Vector2.one * lamp.coreRadius * 3);
                }
            }
        }

        private readonly List<PointPlacement> points = new List<PointPlacement>();
        // Values index the sorted proxies so animated frames use their current ground reference.
        private readonly Dictionary<Renderer, int> fixtures = new Dictionary<Renderer, int>();
        private readonly MaterialPropertyBlock pointProperties = new MaterialPropertyBlock();
        private static readonly int PointSource = Shader.PropertyToID("_TRPointSource");
        private static readonly int PointMask = Shader.PropertyToID("_TRPointMask");
        private static readonly int PointHorizontal = Shader.PropertyToID("_TRPointHorizontal");
        private int pointRevision = -1;
        private Rect pointBounds;
        private RenderTexture pointFog;
        private float fogPixelsPerUnit;

        private bool NeedsFilteredMist()
        {
            foreach (var point in points)
            {
                var lamp = point.lamp;
                var draft = pointPreview?.Invoke(lamp);
                var profile = draft ? draft : lamp.profile;
                if (profile && profile.mistScatter > 0 && profile.mistSoftness > 0) return true;
            }
            return false;
        }
        internal float? clockHour;
        internal bool lampsOff, lampsOn;

        // Only the Scene preview renderer supplies a draft. Camera renderers use the scene bindings.
        internal System.Func<HeightPointLight, HeightPointLightProfile> pointPreview;
        internal bool debugPointShadows;
        internal enum PointOcclusion { Normal, IgnoreFixture, Off }
        internal PointOcclusion previewOcclusion;

        private float PointPower(HeightPointLight lamp)
        {
            var draft = pointPreview?.Invoke(lamp);
            if (draft) return draft.Power(clockHour ?? hour);
            // Keep manual lights and the fixture geometry intact during grid events.
            if (lamp.FollowClock)
            {
                if (lampsOff) return 0;
                if (lampsOn) return Mathf.Max(0, lamp.profile ? lamp.profile.intensity : lamp.intensity);
            }
            return lamp.Power(clockHour ?? hour);
        }

        private void RefreshPointFixtures()
        {
            if (pointRevision == HeightPointLight.Revision) return;
            pointRevision = HeightPointLight.Revision;
            fixtures.Clear();
            dirty = true;
            foreach (var lamp in HeightPointLight.Active)
            {
                if (!lamp || !lamp.isActiveAndEnabled) continue;
                lamp.RefreshFixture();
                if (lamp.Fixture) fixtures[lamp.Fixture] = -1;
            }
        }

        internal PointPlacement ResolvePoint(HeightPointLight lamp)
        {
            var center = lamp.Center;
            var point = new PointPlacement
            {
                lamp = lamp, center = center, height = lamp.height, groundY = center.y - lamp.height
            };
            if (!lamp.Fixture || !fixtures.TryGetValue(lamp.Fixture, out int index) ||
                (uint)index >= proxies.Count || proxies[index].source != lamp.Fixture) return point;

            var proxy = proxies[index];
            float gain = Gain(proxy);
            float pixel = proxy.bounds.size.y / proxy.volume.Image.H * gain;
            point.owner = proxy.id;
            point.supportLimit = proxy.lift + proxy.volume.FixtureFootBand * pixel;
            if (lamp.heightMode == HeightPointLight.HeightMode.Automatic &&
                proxy.volume.TryFixtureHeight(proxy.bounds, center.y, gain, proxy.lift, out float groundY, out float height))
            {
                point.automatic = true;
                point.groundY = groundY;
                point.height = height;
            }
            return point;
        }

        private void CollectPoints(Rect visible)
        {
            points.Clear();
            Rect needed = visible;
            foreach (var lamp in HeightPointLight.Active)
            {
                if (!lamp || !lamp.isActiveAndEnabled) continue;
                var go = lamp.gameObject;
                if (view != 0 || (coverage.cullingMask & (1 << go.layer)) == 0 ||
                    coverage.hidden?.Invoke(go) == true || PointPower(lamp) <= 0 ||
                    (lamp.emitter && !lamp.emitter.gameObject.activeInHierarchy) ||
                    (lamp.Fixture && coverage.Excluded(lamp.Fixture))) continue;

                var point = ResolvePoint(lamp);
                Vector2 span = point.Span;
                if (!visible.Overlaps(new Rect(point.center - span, 2 * span))) continue;
                points.Add(point);
                Vector2 ground = new Vector2(point.center.x, point.groundY);
                needed.min = Vector2.Min(needed.min, ground);
                needed.max = Vector2.Max(needed.max, ground);
            }
            if (pointBounds != needed) rebake = true;
            pointBounds = needed;
        }

        private RenderTexture PointFog(int w, int h)
        {
            if (!pointFog || pointFog.width != w || pointFog.height != h)
            {
                VfxResources.Release(pointFog);
                pointFog = new RenderTexture(w, h, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear)
                {
                    hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Trilinear,
                    useMipMap = true, autoGenerateMips = false,
                    wrapMode = TextureWrapMode.Clamp, name = "Height point light fog"
                };
            }
            return pointFog;
        }

        private void DrawPoints(CommandBuffer cmd, RenderTargetIdentifier target)
        {
            cmd.SetRenderTarget(target, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
            foreach (var point in points)
            {
                var lamp = point.lamp;
                Vector2 center = point.center, span = point.Span;
                var draft = pointPreview?.Invoke(lamp);
                var profile = draft ? draft : lamp.profile;
                pointProperties.SetFloat("_PointDebug", debugPointShadows && draft ? 1 : 0);
                var mode = draft ? previewOcclusion : PointOcclusion.Normal;
                float strength = profile ? profile.contactStrength : lamp.shadowStrength;
                if (mode == PointOcclusion.Off) strength = 0;
                bool soft = profile && profile.soften && profile.farSoftness > 0 && strength > 0;
                var rgb = profile ? profile.color : lamp.color;
                if (QualitySettings.activeColorSpace == ColorSpace.Linear) rgb = rgb.linear;
                rgb *= PointPower(lamp);
                pointProperties.SetFloat("_PointSupportLimit", mode == PointOcclusion.Normal ? point.supportLimit : -1);
                pointProperties.SetTexture("_PointField", heights);
                pointProperties.SetVector("_PointRect", new Vector4(center.x, center.y, span.x, span.y));
                pointProperties.SetVector("_PointLight", new Vector4(center.x, point.groundY,
                    point.height, Mathf.Max(.01f, lamp.radius)));
                // A zero direction bypasses cone attenuation for omnidirectional lamps.
                Vector4 cone = Vector4.zero;
                if (lamp.coneAngle < 360f)
                {
                    Vector2 forward = lamp.transform.up;
                    float half = .5f * Mathf.Deg2Rad * lamp.coneAngle;
                    float outer = Mathf.Cos(half);
                    float inner = Mathf.Cos(half * (1 - lamp.coneSoftness));
                    cone = new Vector4(forward.x, forward.y, outer, 1f / Mathf.Max(.00001f, inner - outer));
                }
                pointProperties.SetVector("_PointCone", cone);
                pointProperties.SetVector("_PointColor", new Vector4(rgb.r, rgb.g, rgb.b, strength));
                float scatter = profile ? profile.mistScatter : lamp.mistScatter;
                float footprint = profile ? .5f * lamp.radius * profile.mistSoftness * fogPixelsPerUnit : 0;
                float lod = scatter > 0 && footprint > 1 ? Mathf.Log(footprint, 2) : 0;
                pointProperties.SetFloat("_PointMistLod", lod);
                pointProperties.SetVector("_PointCore", new Vector4(lamp.coreRadius, lamp.emission, scatter, point.owner));
                pointProperties.SetVector("_PointShadow", profile
                    ? new Vector4(profile.farStrength, Mathf.Max(.001f, profile.farDistance),
                        profile.contactSoftness, profile.farSoftness)
                    : new Vector4(strength, 1, 0, 0));
                if (!soft)
                {
                    DrawPointPass(cmd, 16);
                    continue;
                }

                DrawPointMask(cmd, center, span, profile.sourceRadius);
                cmd.SetRenderTarget(target, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                DrawPointPass(cmd, 19);
                cmd.ReleaseTemporaryRT(PointHorizontal);
                cmd.ReleaseTemporaryRT(PointMask);
            }
            cmd.ReleaseTemporaryRT(PointSource);
        }

        private void DrawPointPass(CommandBuffer cmd, int pass)
        {
            cmd.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 6, 1, pointProperties);
        }

        private void DrawPointMask(CommandBuffer cmd, Vector2 center, Vector2 span, float sourceRadius)
        {
            // Snap to camera pixels so the two filter axes sample the same receivers.
            float w = overlay.width, h = overlay.height;
            var scale = new Vector2(w / lastBounds.width, h / lastBounds.height);
            var min = Vector2.Max(Vector2.zero, Vector2.Scale(center - span - lastBounds.min, scale));
            var max = Vector2.Min(new Vector2(w, h), Vector2.Scale(center + span - lastBounds.min, scale));
            int x = Mathf.FloorToInt(min.x), y = Mathf.FloorToInt(min.y);
            int width = Mathf.Max(1, Mathf.CeilToInt(max.x) - x);
            int height = Mathf.Max(1, Mathf.CeilToInt(max.y) - y);
            pointProperties.SetVector("_PointWindow", new Vector4(x / w, y / h, width / w, height / h));
            pointProperties.SetVector("_PointFilter", new Vector4(1f / width, 1f / height, sourceRadius * scale.x, 0));
            cmd.GetTemporaryRT(PointMask, width, height, 0, FilterMode.Point, surfaces.format, RenderTextureReadWrite.Linear);
            cmd.GetTemporaryRT(PointHorizontal, width, height, 0, FilterMode.Point, surfaces.format, RenderTextureReadWrite.Linear);
            cmd.SetRenderTarget(PointMask, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
            DrawPointPass(cmd, 17);
            cmd.SetRenderTarget(PointHorizontal, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
            DrawPointPass(cmd, 18);
        }
    }
}

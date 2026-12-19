using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace TidalResonance.VFX
{
    internal interface IFogDensity
    {
        void DrawDensity(Rect viewport, RenderTexture target);
    }

    // All active polygons share immutable noise, but keep independent advection histories.
    internal sealed class FogNoise : IDisposable
    {
        private Texture2D flow, mist;

        internal void Bind(Material material)
        {
            if (!flow) flow = FogFlow.Create();
            if (!mist) mist = FogFlow.CreateMist();
            material.SetTexture("_Flow", flow);
            material.SetTexture("_MistNoise", mist);
        }

        public void Dispose()
        {
            VfxResources.Release(flow);
            VfxResources.Release(mist);
        }
    }

    internal sealed class FogWorld : IDisposable, IFogDensity
    {
        private sealed class Layer
        {
            internal FogSimulation simulation;
            internal FogVariant last;
            internal float progress;
        }

        private readonly FogNoise noise = new FogNoise();
        private readonly Shader shader;
        private readonly MapCoverage coverage;
        private readonly FogMap map;
        private readonly Layer[] layers;
        internal string Error { get; private set; }

        internal FogWorld(FogMap map, Shader shader, MapCoverage coverage)
        {
            this.shader = shader;
            this.coverage = coverage;
            this.map = map;
            layers = new Layer[map.areas.Count];
            for (int i = 0; i < layers.Length; i++) layers[i] = new Layer();
        }

        internal float Progress(int index) => layers[index].progress;

        internal void Step(Vector2? player, float dt, int debugArea = -1, bool reseed = false, float? force = null)
        {
            Error = null;
            for (int i = 0; i < layers.Length; i++)
            {
                var area = map.areas[i];
                var type = map.categories[area.category];
                var layer = layers[i];
                var variant = type.Active;
                bool inside = variant != null && player.HasValue && area.Contains(player.Value);
                layer.progress = force.HasValue ? (variant == null ? 0 : force.Value) :
                    type.Advance(layer.progress, inside, dt);
                if (layer.progress <= 0 && i != debugArea)
                {
                    layer.simulation?.Dispose();
                    layer.simulation = null;
                    layer.last = null;
                    continue;
                }
                if (variant != null) layer.last = variant;
                var sim = layer.simulation ??= new FogSimulation(shader, coverage, noise);
                sim.NeedsSeed |= reseed;
                sim.Step(area, type, layer.last ?? type.variants[0], layer.progress, dt);
                if (sim.Error != null) Error = sim.Error;
            }
        }

        private static bool Visible(Layer layer, Rect viewport) =>
            layer.progress > 0 && layer.simulation != null && layer.simulation.Covers(viewport);

        internal IFogDensity DensitySource(Rect viewport)
        {
            foreach (var layer in layers)
                if (Visible(layer, viewport)) return this;
            return null;
        }

        public void DrawDensity(Rect viewport, RenderTexture target)
        {
            bool blend = false;
            foreach (var layer in layers)
            {
                if (!Visible(layer, viewport)) continue;
                layer.simulation.DrawDensity(viewport, target, blend);
                blend = true;
            }
        }

        internal void Composite(CommandBuffer cmd, RenderTargetIdentifier target, RenderTextureDescriptor desc, Rect viewport)
        {
            foreach (var layer in layers)
                if (Visible(layer, viewport)) layer.simulation.Composite(cmd, target, desc, viewport);
        }

        internal void Composite(RenderTexture target, Rect viewport, int view, int selected)
        {
            if (view != 0)
            {
                layers[selected].simulation?.Composite(target, viewport, view);
                return;
            }
            foreach (var layer in layers)
                if (Visible(layer, viewport)) layer.simulation.Composite(target, viewport, 0);
        }

        public void Dispose()
        {
            foreach (var layer in layers) layer.simulation?.Dispose();
            noise.Dispose();
        }
    }
}

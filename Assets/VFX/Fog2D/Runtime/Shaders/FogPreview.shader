Shader "Hidden/TidalResonance/FogPreview"
{
    Properties
    {
        _MainTex ("Source", 2D) = "black" {}
        _Flow ("Periodic field", 2D) = "gray" {}
        _MistNoise ("Dual-speed mist", 2D) = "gray" {}
        _Cloud ("World history", 2D) = "black" {}
        _MapMask ("Map coverage", 2D) = "white" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #include "UnityCG.cginc"

        sampler2D _MainTex, _Flow, _MistNoise, _Cloud;
        sampler2D _MapMask;
        float4 _MapUV;
        float4 _Domain, _Viewport;   // World XY origin and dimensions
        sampler2D _RegionMask, _EdgeCurves;
        float4 _EdgeCurves_TexelSize;
        float2 _BreakupRange;
        float4 _Edges[64]; // Start and end, same limit as FogPolygon.Limit
        int _EdgeCount, _View;
        float4 _Shape;              // Vortex scale, stretch, strength, fine detail
        float4 _Motion;             // Flow direction, drift distance, evolution phase
        float4 _Wind;               // Mist velocity and accumulated travel
        float4 _Mist;               // Cloud scale, detail retention, turbulence, incoming amount
        float4 _Weather;            // Progress, patch scale, local contrast, outer fade width
        float4 _Appearance;         // Density, coverage, softness, refraction distance
        float4 _FogTint;
        float _Step, _Seed, _HorizontalStretch;

        float2 velocity(float2 p) { return (tex2D(_Flow, p).rg * 255 - 128) / 127; }
        float noiseAt(float2 p) { return tex2D(_Flow, p).b; }

        float2 vortex(float2 world)
        {
            float2 axis = _Motion.xy, across = float2(-axis.y, axis.x);
            float2 p = float2(dot(world, axis) - _Motion.z, dot(world, across));
            p /= _Shape.x * float2(_Shape.y, 1);
            float t = _Motion.w;
            float2 a = cos(.74*t)*velocity(p) + sin(.74*t)*velocity(p + float2(.43,.31));
            float2 bP = 2.17*p + .13*a + .37;
            float2 b = cos(1.13*t)*velocity(bP) + sin(1.13*t)*velocity(bP + float2(.27,.59));
            float2 cP = 4.8*p + .22*b + .14*a;
            float2 c = cos(1.87*t)*velocity(cP) + sin(1.87*t)*velocity(cP + float2(.64,.38));
            float2 v = a + .58*b + _Shape.w*.78*c;
            return _Shape.z * (axis*v.x + across*v.y);
        }

        // Bake only when the outline or fade width changes.
        float4 BakeMask(v2f_img input) : SV_Target
        {
            float2 world = _Domain.xy + input.uv * _Domain.zw;
            bool inside = false;
            float d2 = 1e12;
            [loop] for (int i = 0; i < _EdgeCount; i++)
            {
                float2 a = _Edges[i].xy, b = _Edges[i].zw;
                float2 e = b - a, p = world - a;
                float2 delta = p - e * saturate(dot(p,e) / max(dot(e,e), 1e-8));
                d2 = min(d2, dot(delta, delta));
                float side = e.x * p.y - e.y * p.x;
                if ((a.y > world.y) != (b.y > world.y) && (side > 0) == (e.y > 0)) inside = !inside;
            }
            // Store signed distance in the existing R8 texture. The trigger is at 0.5.
            float distanceIn = (inside ? 1 : -1) * sqrt(d2) / max(.001, _Weather.w);
            return saturate(.5 + .5 * distanceIn).xxxx;
        }

        float2 fastTravel(float2 delta)
        {
            return (2.9 * delta - .22 * float2(-delta.y, delta.x)) / float2(1.8, 1.7);
        }

        float structureAt(float2 layers)
        {
            return smoothstep(.26, .26 + 1.0/2.2, dot(layers, float2(.62, .38)));
        }

        // R/B carry slow and fast histories. G carries local fog volume.
        float4 Advect(v2f_img input) : SV_Target
        {
            float2 world = _Domain.xy + input.uv * _Domain.zw;
            float2 curl = 4.8 * _Mist.z * vortex(world);
            float2 v = _Wind.xy + curl;
            float2 prev = input.uv - _Step * v / _Domain.zw;
            float2 prevFast = input.uv - _Step * (fastTravel(_Wind.xy) + curl) / _Domain.zw;
            float2 history = tex2D(_MainTex, prev).rg;
            float historyFast = tex2D(_MainTex, prevFast).b;
            // 16 base cells per tile, preserving the approximate old 2-unit cloud size.
            // Apply world-X stretch after travel so neither layer changes speed or direction.
            float2 tile = 32 * _Mist.x * float2(_HorizontalStretch, 1);
            float slow = tex2D(_MistNoise, (world - _Wind.zw) / tile).r;
            float fast = tex2D(_MistNoise, (world - fastTravel(_Wind.zw)) / tile * float2(1.8, 1.7)).r;
            float fine = 1 - smoothstep(.30, 1.65, _Mist.x);

            // The upstream strip lies outside the visible region, even at the transition boundary.
            float2 distanceIn = lerp(1-input.uv, input.uv, step(0,v)) * _Domain.zw;
            float2 inlet = 1 - smoothstep(0, 1.5, distanceIn);
            float rate = dot(inlet,abs(v)) * 3;
            float renew = _Mist.y * lerp(.08, 1.15, fine);
            bool reset = _Seed > .5 || any(prev < 0) || any(prev > 1);
            bool resetFast = _Seed > .5 || any(prevFast < 0) || any(prevFast > 1);
            float refresh = 1-exp(-_Step*(rate+renew));
            float2 layers = float2(reset ? slow : lerp(history.r, slow, refresh),
                                   resetFast ? fast : lerp(historyFast, fast, refresh));
            float structure = structureAt(layers);

            // Fixed damp patches and moving structure reach the onset threshold at different times.
            float2 site = world / (5 * _Weather.y);
            float wet = .72*noiseAt(site+float2(.37,.19)) + .28*noiseAt(site*2.1+.83);
            float local = lerp(.5, wet, _Weather.z);
            float threshold = .85 - .7 * (.78*local + .22*structure);
            float target = lerp(.55, 1, local) * smoothstep(threshold-.15, threshold+.15, _Weather.x);
            float incoming = _Weather.x * _Mist.w;
            float amount = reset ? (_Seed > .5 ? target : incoming) : lerp(history.g, incoming, 1-exp(-_Step*rate));
            float response = target > amount ? 1.6 : lerp(1.2,.32,_Weather.x);
            amount = lerp(amount, target, 1-exp(-_Step*response));
            return float4(layers.x, amount, layers.y, 1);
        }

        bool OnMap(float2 uv)
        {
            float2 p = _MapUV.xy + uv * _MapUV.zw;
            return all(p >= 0) && all(p < 1) && tex2Dlod(_MapMask, float4(p, 0, 0)).r > .5;
        }

        float4 Composite(v2f_img input) : SV_Target
        {
            float2 uv = input.uv;
            float2 world = _Viewport.xy + uv * _Viewport.zw;
            float2 localUV = (world - _Domain.xy) / _Domain.zw;
            float field = tex2D(_RegionMask, localUV).r;
            // Bilinear filtering can bleed a fraction of an R8 step across either limit.
            if (field > 1 - .5 / 255) field = 1;
            if (_View == 0 && !OnMap(uv)) return tex2D(_MainTex, uv);
            if (field < .5 / 255 || any(localUV < 0) || any(localUV > 1))
                return _View == 0 ? tex2D(_MainTex, uv) : float4(0,0,0,1);

            float3 cloud = tex2D(_Cloud, localUV).rgb;
            // Warp only within the selected interval. A collapsed interval is a smooth, unwarped edge.
            float t = 1 - field;
            float span = max(0, _BreakupRange.y - _BreakupRange.x);
            float u = saturate((t - _BreakupRange.x) / max(.00001, span));
            float body = smoothstep(.38, .68, dot(cloud.rb, float2(.82, .18)));
            float envelope = 4 * u * (1 - u);
            t += (.5 - body) * span * .375 * envelope * envelope;
            if (_View == 3) return float4((1 - t).xxx, 1);

            float sampleU = lerp(.5 * _EdgeCurves_TexelSize.x, 1 - .5 * _EdgeCurves_TexelSize.x, t);
            float2 edge = tex2D(_EdgeCurves, float2(sampleU, .5)).rg;
            float density = _Appearance.x * edge.r;
            float coverage = _Appearance.y * edge.g;
            float mid = 1 - coverage;
            float pattern = smoothstep(mid-_Appearance.z, mid+_Appearance.z, structureAt(cloud.rb));
            float fog = density * pattern * cloud.g * smoothstep(0,.24,_Weather.x);
            if (_View == 1) return float4(fog.xxx, 1);
            float2 flow = vortex(world);
            if (_View == 2) return float4(edge.r * float3(.5+flow, .2+length(flow)), 1);
            float2 offset = flow * (_Appearance.w * fog) / _Viewport.zw;
            float2 distorted = saturate(uv + offset);
            float4 background = tex2D(_MainTex, OnMap(distorted) ? distorted : uv);
            return float4(lerp(background.rgb, _FogTint.rgb, fog), background.a);
        }
        ENDCG
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Advect
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Composite
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment BakeMask
            ENDCG
        }
        Pass
        {
            Blend One OneMinusSrcColor
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Composite
            ENDCG
        }
    }
}

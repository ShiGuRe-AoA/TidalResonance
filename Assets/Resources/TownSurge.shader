Shader "TidalResonance/Town Surge"
{
    Properties
    {
        [HideInInspector] _MainTex ("Lit town", 2D) = "black" {}
        _ReflectionStrength ("Reflection strength", Range(0,1)) = .38
        [HideInInspector] _GradeA ("Current time LUT", 3D) = "" {}
        [HideInInspector] _GradeB ("Next time LUT", 3D) = "" {}
        [HideInInspector] _DayExposure ("Exposure", Float) = 1
        [HideInInspector] _FoamSpread ("Breaker spread", Range(0,1)) = 1
        _Surge ("Front, seconds, relative travel, cover", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent+50" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Tags { "LightMode"="Universal2D" }
            Cull Off ZWrite Off ZTest Always
            Blend Off
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "Assets/VFX/VolumetricLight2D/Runtime/Shaders/SceneColorVolume.cginc"
            float4 _Visible, _Surge, _WaterProfile;
            float3 _ClearGain, _RainGain;
            sampler2D _WeatherMap;
            sampler2D _MainTex, _Receivers;
            float _FoamSpread, _WeatherDifference, _HeightScale, _DayExposure, _ReflectionStrength;
            float Hash(float2 p)
            {
                float3 q = frac(p.xyx * float3(.1031,.1030,.0973));
                q += dot(q, q.yzx + 33.33);
                return frac((q.x+q.y)*q.z);
            }
            float Noise(float2 p)
            {
                float2 ip = floor(p), f = frac(p);
                f = f*f*(3-2*f);
                return lerp(lerp(Hash(ip),Hash(ip+float2(1,0)),f.x),
                    lerp(Hash(ip+float2(0,1)),Hash(ip+1),f.x),f.y);
            }
            // Local rise above the shoal. The foam rolls up faster than the
            // sheet below it and settles back before the deeper water arrives.
            float FrontLift(float level)
            {
                float rise = smoothstep(0,.09,level);
                float sheet = .036 * (1-smoothstep(.35,1.18,level));
                float roll = .12 * (1-smoothstep(.16,.49,level));
                return rise * (sheet + roll);
            }

            float WaterHeight(float run)
            {
                return run * (_WaterProfile.x + _WaterProfile.y * run);
            }

            // Sample at the projected foot so a vertical column sees one moving waterline.
            // Fade the short chop in first and leave the leading sheet undisturbed.
            float SurfaceLift(float2 uv, float2 surface, float level)
            {
                float lip = FrontLift(level);
                if (surface.r <= 0) return lip;
                float2 foot = _Visible.xy + uv * _Visible.zw - float2(0, surface.g);
                float depth = WaterHeight(max(0, _Surge.x - foot.y));
                float swell = sin(dot(foot, float2(1.83, 1.48)) - 4.1 * _Surge.y);
                float chop = sin(dot(foot, float2(-7.3, 5.25)) - 8.7 * _Surge.y);
                return lip + .076 * smoothstep(.06,.52,depth) * swell
                           + .028 * smoothstep(.04,.24,depth) * chop;
            }

            // Distance the front must travel past this screen position to clear the surface.
            float Clearance(float2 surface, float lift)
            {
                // Invert the depth profile at the object's foot. The shallow leading
                // sheet can wash over the ground while even a low post stays visible.
                float height = max(0, surface.r / max(.01, _HeightScale) - lift);
                // Positive root of WaterHeight(run) = height, stable even at the lip.
                float slope = max(.001, _WaterProfile.x);
                float run = 2 * height / (slope + sqrt(slope*slope + 4*_WaterProfile.y*height));
                return max(0, run - surface.g);
            }

            // A raised silhouette can occlude the wave without touching it.
            // Limit foam and deflection to the part close to the local waterline.
            float Barrier(float2 uv, float level)
            {
                uv = saturate(uv);
                float2 surface = tex2Dlod(_Receivers, float4(uv,0,0)).rg;
                if (surface.r <= 0) return 0;
                float lift = SurfaceLift(uv, surface, level);
                float delay = Clearance(surface, lift);
                float waterHeight = WaterHeight(max(0, level + surface.g));
                float contact = 1-smoothstep(.08,.32,surface.g - waterHeight - lift);
                return contact * smoothstep(.015,.13,delay) * smoothstep(-.025,.14,delay - level);
            }

            float Crest(float x)
            {
                float t = _Surge.y;
                // Keep in sync with TownFlood.Crest, including the standing swell.
                return _Surge.x + (.26+.09*sin(t*2.3))*sin(1.34*x+.24*sin(t))
                    + .12*sin(3.17*x-.43*t) + .055*sin(8.2*x+.9*t);
            }

            float FrontEdge(float x, float d, float behind, out float chop, out float spray)
            {
                chop = Noise(float2(x*5+.16*sin(_Surge.y), -behind*6-_Surge.z*4));
                spray = Noise(float2(x*19, -behind*21-_Surge.z*18));
                return d + (chop-.5)*.21 + (spray-.5)*.095;
            }

            float Depth(float level, float delay)
            {
                return lerp(level-delay, max(level-delay,3.8), _Surge.w);
            }

            float WaterLevel(float edge, float behind)
            {
                return lerp(edge, behind, smoothstep(0,1.65,edge));
            }

            // Find the first dry surface upscreen. The pivot moves with the contact line,
            // including when the water climbs an exposed wall below the main front.
            float3 ReflectTown(float2 uv, float edge, float behind, float2 ripple, float3 water)
            {
                const float reach = 1.4;
                float low = 0, high = 0;
                [loop] for (int n = 1; n <= 8; n++)
                {
                    high = n * (reach / 8);
                    float2 q = uv + float2(0, high / _Visible.w);
                    if (q.y >= 1) return water;
                    float level = WaterLevel(edge-high, behind-high);
                    float2 surface = tex2Dlod(_Receivers, float4(q,0,0)).rg;
                    float barrier = Clearance(surface, SurfaceLift(q, surface, level));
                    if (level <= barrier) break;
                    low = high;
                }
                if (low >= high) return water;
                [unroll] for (int j = 0; j < 3; j++)
                {
                    float mid = (high+low)*.5;
                    float2 q = uv + float2(0, mid / _Visible.w);
                    float level = WaterLevel(edge-mid, behind-mid);
                    float2 surface = tex2Dlod(_Receivers, float4(q,0,0)).rg;
                    float barrier = Clearance(surface, SurfaceLift(q, surface, level));
                    if (level <= barrier) high = mid;
                    else low = mid;
                }
                float2 offset = float2(0, high * (1 + 1/.88)) + ripple * float2(.046,.015);
                float2 mirror = uv + offset / _Visible.zw;
                if (any(mirror <= 0) || any(mirror >= 1)) return water;
                float4 source = tex2Dlod(_Receivers, float4(mirror,0,0));
                if (source.r <= .001) return water;
                // Recheck at the actual rippled source. The crest may differ across a thin post.
                float2 p = floor((_Visible.xy + mirror * _Visible.zw) * 50) * .02;
                float chop, spray;
                float dist = _Surge.x - p.y;
                float lip = FrontEdge(p.x, Crest(p.x)-p.y, dist, chop, spray);
                float sourceLevel = WaterLevel(lip,dist);
                float sourceLift = SurfaceLift(mirror, source.rg, sourceLevel);
                if (Depth(sourceLevel, Clearance(source.rg, sourceLift)) > 0) return water;
                float fade = 1-smoothstep(.12,reach,high);
                float2 border = saturate(min(mirror, 1-mirror) * 64);
                float3 reflected = tex2Dlod(_MainTex,float4(mirror,0,0)).rgb * float3(.68,.84,.94);
                return lerp(water, reflected, _ReflectionStrength * fade * border.x * border.y);
            }

            float3 Froth(float light)
            {
                // Stepped shadow, body and highlights keep the pixel-scale relief.
                float shade = .46*step(.37,light) + .32*step(.54,light) + .22*step(.68,light);
                return lerp(float3(.32,.44,.50),float3(.496,.605,.627),shade);
            }

            // Treat the complete unlit pixel like a sprite, including depth and foam.
            float3 LitSea(float3 rgb, float3 gain)
            {
                return SceneGrade(rgb, gain, _ClearGain) * _DayExposure;
            }

            half4 Frag(v2f_img i) : SV_Target
            {
                float2 p = floor((_Visible.xy + i.uv * _Visible.zw) * 50) * .02;
                float overcast = tex2D(_WeatherMap, i.uv).r * _WeatherDifference;
                float3 gain = lerp(_ClearGain, _RainGain, overcast);
                float x = p.x;
                // Read the lit town only on dry land or at a mirrored source point.
                float distanceBehind = _Surge.x - p.y;
                float d = Crest(x) - p.y;
                // Only the end-of-day curtain may override a roof still above the water.
                float cover = _Surge.w;
                if (d < -.54 && cover == 0) return tex2Dlod(_MainTex,float4(i.uv,0,0));

                // Projected height delays wetting, never the phase of the wave or foam.
                float4 receiver = tex2Dlod(_Receivers, float4(i.uv,0,0));
                // Move each layer in world space. Only the shoreline uses the displaced
                // crest. Feeding d into these UVs would shear every ripple with its slope.
                float2 flow = float2(x, p.y - _Surge.x - _Surge.z);
                float drift = Noise(flow * float2(.72,1.45));
                float chop, spray;
                float edge = FrontEdge(x, d, distanceBehind, chop, spray);
                // Start at zero depth and relax towards the mean water level behind the lip.
                float level = WaterLevel(edge, distanceBehind);
                float lift = SurfaceLift(i.uv, receiver.rg, level);
                float delay = Clearance(receiver.rg, lift);
                float depth = Depth(level, delay);
                float foam = chop*.61 + spray*.39;
                if (depth <= 0)
                {
                    // Discrete spray ahead of the lip cannot paint a dry roof.
                    if (delay == 0 && spray+chop*.36+edge*1.1 > .95)
                        return half4(LitSea(Froth(foam), gain),1);
                    return tex2Dlod(_MainTex,float4(i.uv,0,0));
                }

                // Deflect nearby ripples away from the obstacle, leaving the main swell continuous.
                // Local water rise measures the advance since this part of town was hit.
                float spread = smoothstep(.42,2.2,level);
                float contact = 0;
                if (cover < 1)
                {
                    float reach = .15 + .14*chop + .05*drift + spread*(.32+.28*drift);
                    // A spiral avoids projecting four copies of a narrow post. Rotate
                    // smoothly with the current so adjacent pixels share similar probes.
                    float2 axis;
                    sincos(4*drift + 1.35*chop, axis.y, axis.x);
                    float2 push = 0;
                    [unroll] for (int n = 0; n < 12; n++)
                    {
                        float t = (n+.5)/12;
                        float2 delta = axis * (reach * (.12+.88*t));
                        float hit = Barrier(i.uv + delta/_Visible.zw, level - delta.y) * (1-.46*t*t);
                        contact = max(contact, hit);
                        push -= axis * hit;
                        // Golden angle between consecutive samples.
                        axis = mul(float2x2(-.737369,-.675490,.675490,-.737369),axis);
                    }
                    float impact = smoothstep(0,.03,depth) * (1-cover);
                    contact *= impact;
                    flow += push * (.036*impact);
                }

                // Break up the reflected sky into broad facets and short horizontal glints.
                float streak = Noise(flow * float2(2,11) + .32*drift);
                float ripple = Noise(flow * float2(6,32) + .48*drift);
                float facets = floor(saturate(drift*.52 + streak*.35 + ripple*.2)*6)/6;
                float facing = streak*.7 + ripple*.3;
                float glint = smoothstep(.77,.85,facing) * (.32 + .68*drift) * (1 - .7*overcast);
                // Shade the continuous surface. Reusing the wetting delay here
                // would paint a bright copy of each submerged roof on the sea.
                float run = max(0,level);
                float shallow = exp2(-.15*run - 1.5*WaterHeight(run)) * (1-cover);
                float sparkle = glint * (.36 + .64*shallow);
                // Fixed linear teal palette, independent of the scene clock.
                float3 pigment = lerp(float3(.055,.49,.43),float3(.105,.55,.48),facets);
                // Lift the deep end more than the shallows, keeping small ripples subdued.
                float waterLight = lerp(.225,.335,facets) + .58*shallow + .68*sparkle;

                // One breaker. Vary the thickness along the crest and break its back
                // into islands, without a second band at a fixed distance behind it.
                float width = .07 + .28*drift + .17*chop;
                float lip = 1-smoothstep(width*.42, width*1.6, edge);
                float bubbles = smoothstep(.48,.76,.65*spray+.35*chop);
                float remnants = bubbles * (1-smoothstep(.12,1.24,edge));
                float breaker = max(lip,remnants) * (1-cover);
                float density = max(breaker, contact * (1-.86*spread));
                // The dense core stays opaque. Only coverage breaks up at the edges.
                if (density > .82 - .63*foam)
                {
                    float light = .45*chop + .55*spray + .26*(density-.72);
                    // Shade the raised cap and the back face independently of water depth.
                    light += lip * (.14*smoothstep(.06,.12,lift) - .12*_FoamSpread);
                    light -= .16*lip*smoothstep(.16,.36,level);
                    return half4(LitSea(Froth(light), gain),1);
                }
                // A short shadow under the curling lip follows its irregular width.
                float back = smoothstep(.65,1.15,edge/width) * (1-smoothstep(1.15,1.85,edge/width));
                waterLight *= 1 - .16*back*(1-cover);
                pigment *= waterLight;
                // The breaking foam spreads into thin connected filaments. Sample in
                // flowing world space so only the envelope follows the crest.
                float extent = lerp(.5,1.38+.58*drift,_FoamSpread);
                float wash = (1-smoothstep(.16,extent,edge)) * (1-cover);
                float film = max(.78*contact * spread, wash*.66);
                if (film > .05)
                {
                    // Interleave two curved contours on different grids. Thin threads
                    // follow the main cells instead of tracing horizontal/vertical noise.
                    float2 stream = flow * float2(4.2,3.1);
                    float a = Noise(mul(float2x2(.8,-.6,.6,.8),stream) + .32*float2(chop,spray));
                    float b = Noise(mul(float2x2(1.87,.82,-.82,1.87),stream) + a);
                    float lace = 1-smoothstep(.025,.122,abs(.68*a+.32*b-.5));
                    float threads = 1-smoothstep(.014,.069,abs(b+.32*(a-.5)-.5));
                    float strength = film * max(lace,threads*.7);
                    if (strength > .10)
                    {
                        float3 thin = Froth(.54+.22*spray);
                        return half4(LitSea(lerp(pigment,thin,strength*.70), gain),1);
                    }
                }
                float3 water = LitSea(pigment, gain);
                if (cover < 1 && _ReflectionStrength > 0)
                {
                    float2 rippleOffset = float2(streak,ripple)-.5;
                    water = lerp(ReflectTown(i.uv, edge, distanceBehind, rippleOffset, water), water, cover);
                }
                return half4(water,1);
            }
            ENDCG
        }
    }
}

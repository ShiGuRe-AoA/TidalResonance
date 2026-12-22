Shader "TidalResonance/Town Surge"
{
    Properties
    {
        [HideInInspector] _MainTex ("Lit town", 2D) = "black" {}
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
            float4 _Visible, _Surge;
            float3 _ClearGain, _RainGain;
            sampler2D _WeatherMap;
            sampler2D _MainTex, _Receivers;
            float _WeatherDifference, _HeightScale;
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
            half4 Frag(v2f_img i) : SV_Target
            {
                float2 p = floor((_Visible.xy + i.uv * _Visible.zw) * 50) * .02;
                float overcast = tex2D(_WeatherMap, i.uv).r * _WeatherDifference;
                float3 gain = lerp(_ClearGain, _RainGain, overcast);
                float3 tint = max(gain, float3(.013,.018,.04));
                float3 foamTint = lerp(tint, sqrt(tint), .22);
                float t = _Surge.y, x = p.x;
                // Keep in sync with TownFlood.Crest, including the standing swell.
                float crest = _Surge.x + (.26+.09*sin(t*2.3))*sin(1.34*x+.24*sin(t))
                    + .12*sin(3.17*x-.43*t) + .055*sin(8.2*x+.9*t);
                // Receiver.r is the visible surface elevation, .g its projected
                // distance above the footprint. Never sample the tallest caster.
                float4 receiver = tex2Dlod(_Receivers, float4(i.uv,0,0));
                float height = max(0,receiver.r) / max(.01,_HeightScale);
                float ground = p.y - receiver.g;
                float travel = crest - ground;
                // A ramp rising behind the leading edge, with a crest above the tail.
                // As water levels rise, the contact line climbs from doors to eaves.
                float d = travel - 1.45*height;
                float cover = max(_Surge.w, smoothstep(4.5, 8, crest - p.y));
                d = lerp(d, max(d, 3.8), cover);
                half4 town = tex2Dlod(_MainTex, float4(i.uv,0,0));
                if (d < -.54) return town;
                float2 flow = float2(x + .035*sin(t + 1.7*x), p.y - _Surge.x - _Surge.z);
                float drift = Noise(flow * float2(.72,1.45));
                float chop = Noise(float2(x*5+.22*sin(t),d*6+_Surge.z*5)+drift*3);
                float spray = Noise(float2(x*19,d*17+_Surge.z*12)+chop*2);
                float edge = d + (chop-.5)*.28 + (spray-.5)*.13;
                // Fragments of spray ahead of the curling lip.
                if (edge < 0)
                {
                    float fleck = step(.87,spray+chop*.36+edge*1.1);
                    return half4(lerp(town.rgb, half3(.76,.96,1)*foamTint, .82*fleck), town.a);
                }
                float streak = Noise(flow * float2(2,11) + 2*drift);
                float ripple = Noise(flow * float2(6,32) + drift*4);
                float bands = floor(saturate(drift*.52 + streak*.35 + ripple*.2)*6)/6;
                float3 deep = lerp(float3(.012,.049,.132),float3(.035,.19,.32),bands);
                float3 water = deep + float3(.065,.28,.32)*saturate(1-d*.45);
                water += float3(.14,.36,.37)*step(.84,streak*.7+ripple*.3);
                // A second breaker and eddies leave a broken ribbon of whitewater.
                float foam = chop*.61+spray*.39;
                float ridge = abs(edge-.96-.23*sin(x*3+.6*sin(t*2))-.34*drift);
                float wake = step(ridge,.16)*step(.44,foam);
                float white = max(wake,step(edge,.12+.67*foam*foam));
                white = max(white, step(.73,foam)*step(edge,1.85));
                water = lerp(water,float3(.32,.75,.84),step(edge,.8)*step(.4,foam));
                float3 froth = lerp(float3(.38,.69,.83),float3(.81,.97,1),step(.46,foam));
                float opacity = .15 + .46*smoothstep(0,1.36,edge) + .39*smoothstep(.94,3.5,edge);
                float lip = smoothstep(0,.16,edge) * (1-smoothstep(.16,1.25,edge));
                water *= 1 + .16*lip;
                if (opacity < .999)
                {
                    float2 bend = (float2(chop,drift)-.5) * float2(.095,.05);
                    float2 uv = i.uv + bend*smoothstep(0,.4,edge)/_Visible.zw;
                    // Do not drag a still-dry roof or character into a submerged pixel.
                    float4 other = tex2Dlod(_Receivers, float4(uv,0,0));
                    if (other.a == receiver.a)
                        town.rgb = tex2Dlod(_MainTex,float4(uv,0,0)).rgb;
                }
                float3 submerged = town.rgb * lerp(1, float3(.38,.69,.86), smoothstep(0,2,edge));
                float3 result = lerp(submerged, water*tint, opacity);
                return half4(lerp(result, froth*foamTint, white*.91), town.a);
            }
            ENDCG
        }
    }
}

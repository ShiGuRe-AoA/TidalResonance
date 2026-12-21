Shader "TidalResonance/Town Surge"
{
    Properties { _Surge ("Front, elapsed seconds and night weight", Vector) = (0,0,0,0) }
    SubShader
    {
        Tags { "Queue"="Transparent+50" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Tags { "LightMode"="Universal2D" }
            Cull Off ZWrite Off ZTest Always
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"
            float4 _Visible, _Surge;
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
                half3 tint = lerp(half3(1,1,1), half3(.24,.29,.42), _Surge.z);
                float t = _Surge.y, x = p.x;
                float crest = _Surge.x + .31*sin(1.34*x+2.3*t)
                    + .14*sin(3.17*x-3.9*t) + .055*sin(8.2*x+5*t);
                float d = crest-p.y;
                clip(d + .54);
                float2 flow = float2(x, p.y - t*1.5);
                float drift = Noise(flow * float2(.72,1.45));
                float chop = Noise(float2(x*5+t*.7,d*6+t*2)+drift*3);
                float spray = Noise(float2(x*19,d*17+t*3)+chop*2);
                float edge = d + (chop-.5)*.28 + (spray-.5)*.13;
                // Fragments of spray ahead of the curling lip.
                if (edge < 0)
                {
                    clip(spray+chop*.36+edge*1.1-.87);
                    return half4(half3(.76,.96,1) * tint,.92);
                }
                float streak = Noise(flow * float2(2,11) + 2*drift);
                float ripple = Noise(flow * float2(6,32) + drift*4);
                float bands = floor(saturate(drift*.52 + streak*.35 + ripple*.2)*6)/6;
                float3 deep = lerp(float3(.012,.049,.132),float3(.035,.19,.32),bands);
                float3 water = deep + float3(.065,.28,.32)*saturate(1-d*.45);
                water += float3(.14,.36,.37)*step(.84,streak*.7+ripple*.3);
                // A second breaker and eddies leave a broken ribbon of whitewater.
                float foam = chop*.61+spray*.39;
                float ridge = abs(edge-.96-.23*sin(x*3+t*5)-.34*drift);
                float wake = step(ridge,.16)*step(.44,foam);
                float white = max(wake,step(edge,.12+.67*foam*foam));
                white = max(white, step(.73,foam)*step(edge,1.85));
                water = lerp(water,float3(.32,.75,.84),step(edge,.8)*step(.4,foam));
                water = lerp(water,lerp(float3(.38,.69,.83),float3(.81,.97,1),step(.46,foam)),white);
                return half4(water * tint, max(white,lerp(.81,1,smoothstep(.1,2.7,edge))));
            }
            ENDCG
        }
    }
}

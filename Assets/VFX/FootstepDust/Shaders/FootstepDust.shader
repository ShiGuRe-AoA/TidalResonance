Shader "TidalResonance/Particles/Footstep Dust"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "Universal2D" }
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Off
            ZWrite Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.color = input.color;
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                // A stepped silhouette keeps the dust compatible with pixel art.
                float2 pixel = (floor(input.uv * 6.0) + 0.5) / 6.0 - 0.5;
                float distanceToCenter = abs(pixel.x) + abs(pixel.y) * 1.25;
                half alpha = 1.0 - step(0.62, distanceToCenter);
                half core = 1.0 - step(0.36, distanceToCenter);
                return half4(input.color.rgb, input.color.a * alpha * lerp(0.6, 1.0, core));
            }
            ENDHLSL
        }
    }
}

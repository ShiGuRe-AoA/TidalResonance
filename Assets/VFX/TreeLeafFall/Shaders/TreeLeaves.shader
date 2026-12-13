Shader "TidalResonance/Particles/Tree Leaves"
{
    Properties
    {
        [MainTexture] _MainTex ("Leaf Texture", 2D) = "white" {}
        [Toggle] _UseLeafTexture ("Use Leaf Texture", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Name "TreeLeaves"
            Tags { "LightMode" = "Universal2D" }
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Off
            ZWrite Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float _UseLeafTexture;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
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
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.color = input.color;
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                if (_UseLeafTexture > 0.5)
                    return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, TRANSFORM_TEX(input.uv, _MainTex)) * input.color;

                // Pixelated fallback for previewing the effect before final art is assigned.
                float2 p = floor(input.uv * 12.0) / 12.0 - 0.5;
                float2 leaf = float2(p.x + p.y, p.y - p.x);
                half coverage = step(abs(leaf.y), 0.32 * (1.0 - abs(leaf.x) / 0.67));
                half vein = 1.0 - step(0.05, abs(leaf.y));
                return half4(input.color.rgb * lerp(0.85, 1.0, vein), input.color.a * coverage);
            }
            ENDHLSL
        }
    }
}

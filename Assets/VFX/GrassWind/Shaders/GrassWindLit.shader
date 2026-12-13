// Derived from URP 14.0.12 Sprite-Lit-Default.
Shader "TidalResonance/2D/Grass Wind Lit"
{
    Properties
    {
        _MainTex("Diffuse", 2D) = "white" {}
        _MaskTex("Mask", 2D) = "white" {}
        _NormalMap("Normal Map", 2D) = "bump" {}

        _WindDisplacementPixels("Wind Displacement (Pixels)", Range(0, 4)) = 1.25
        _WindSpeed("Wind Speed", Range(0, 5)) = 1.15
        _WindFrequency("Wind Spatial Frequency", Range(0.1, 12)) = 3.4
        _BandEdgeSoftness("Band Edge Transition Ratio", Range(0, 1)) = 0.12
        _BandSpacingRandomness("Band Spacing Randomness", Range(0, 1)) = 0.45
        _BandDarkness("Band Darkness", Range(0, 1)) = 0.094
        _PixelNoise("Pixel Noise Strength", Range(0, 0.3)) = 0.085
        _PixelsPerUnit("Pixels Per Unit", Float) = 100

        // Legacy properties. They're here so that materials using this shader can gracefully fallback to the legacy sprite shader.
        [HideInInspector] _Color("Tint", Color) = (1,1,1,1)
        [HideInInspector] _RendererColor("RendererColor", Color) = (1,1,1,1)
        [HideInInspector] _Flip("Flip", Vector) = (1,1,1,1)
        [HideInInspector] _AlphaTex("External Alpha", 2D) = "white" {}
        [HideInInspector] _EnableExternalAlpha("Enable External Alpha", Float) = 0
    }

    SubShader
    {
        Tags {"Queue" = "Transparent" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        HLSLINCLUDE
        float _WindDisplacementPixels;
        float _WindSpeed;
        float _WindFrequency;
        float _BandEdgeSoftness;
        float _BandSpacingRandomness;
        float _BandDarkness;
        float _PixelNoise;
        float _PixelsPerUnit;

        float GrassWindWave(float2 positionWS, float time)
        {
            float2 phase = positionWS * _WindFrequency;
            float t = time * _WindSpeed;
            float broad = sin(dot(phase, float2(1.0, 0.35)) - t);
            float secondary = sin(dot(phase, float2(0.4, -1.3)) - t * 1.37 + broad * 0.8);
            float gust = 0.72 + 0.28 * sin(dot(phase, float2(0.13, 0.17)) - t * 0.43);
            return gust * (broad * 0.72 + secondary * 0.28);
        }

        float3 GrassWindPosition(float3 positionWS, float time)
        {
            float wave = GrassWindWave(positionWS.xy, time);
            float displacement = wave * _WindDisplacementPixels / max(_PixelsPerUnit, 1.0);
            positionWS.xy += displacement * float2(1.0, 0.28);
            return positionWS;
        }

        float GrassWindHash(float2 cell)
        {
            return frac(dot(frac(cell * float2(0.1031, 0.11369)), float2(19.19, 23.17)));
        }

        half GrassWindBrightness(float2 positionWS, float time)
        {
            float pixelsPerUnit = max(_PixelsPerUnit, 1.0);
            float2 pixel = floor(positionWS * pixelsPerUnit);
            float2 phase = (pixel + 0.5) * (_WindFrequency / pixelsPerUnit);
            float across = dot(phase, float2(-0.35, 1.0));
            float t = time * _WindSpeed;
            float bend = 0.12 * sin(across * 0.85 + t * 0.41)
                       + 0.06 * sin(across * 1.79 - t * 0.27);
            float cycle = (dot(phase, float2(1.0, 0.35)) - t) / 6.2831853 + bend;

            // Vary width smoothly along each band while keeping a quarter-cycle mean.
            float widthPosition = across * 0.4;
            float2 widthCell = float2(floor(cycle), floor(widthPosition));
            float blend = smoothstep(0.0, 1.0, frac(widthPosition));
            float widthNoise = lerp(GrassWindHash(widthCell + float2(17.0, 61.0)),
                                    GrassWindHash(widthCell + float2(17.0, 62.0)), blend);
            float halfWidth = lerp(0.08, 0.17, widthNoise);
            // Offset each band independently without changing its width.
            float2 spacingCell = float2(widthCell.x, 107.0);
            float spacingSeed = GrassWindHash(spacingCell);
            float spacingNoise = GrassWindHash(spacingCell + spacingSeed * float2(83.1, 7.7));
            float center = 0.5 + (spacingNoise * 2.0 - 1.0) * 0.14 * _BandSpacingRandomness;
            float distanceToBand = abs(frac(cycle) - center);
            float edge = max(halfWidth * _BandEdgeSoftness, 0.0001);
            float band = 1.0 - smoothstep(halfWidth - edge, halfWidth + edge, distanceToBand);

            // Pixel noise varies the darkness inside the band.
            float noise = (GrassWindHash(pixel) - 0.5) * _PixelNoise;
            float depth = saturate(_BandDarkness * (1.0 + noise));
            return (half)(1.0 - band * depth);
        }
        ENDHLSL

        Pass
        {
            Tags { "LightMode" = "Universal2D" }

            HLSLPROGRAM
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"

            #pragma vertex CombinedShapeLightVertex
            #pragma fragment CombinedShapeLightFragment

			// GPU Instancing
            #pragma multi_compile_instancing
            #pragma multi_compile USE_SHAPE_LIGHT_TYPE_0 __
            #pragma multi_compile USE_SHAPE_LIGHT_TYPE_1 __
            #pragma multi_compile USE_SHAPE_LIGHT_TYPE_2 __
            #pragma multi_compile USE_SHAPE_LIGHT_TYPE_3 __
            #pragma multi_compile _ DEBUG_DISPLAY

            struct Attributes
            {
                float3 positionOS   : POSITION;
                float4 color        : COLOR;
                float2  uv          : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4  positionCS  : SV_POSITION;
                half4   color       : COLOR;
                float2  uv          : TEXCOORD0;
                half2   lightingUV  : TEXCOORD1;
                #if defined(DEBUG_DISPLAY)
                float3  positionWS  : TEXCOORD2;
                #endif
                float2 windPositionWS : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/LightingUtility.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            TEXTURE2D(_MaskTex);
            SAMPLER(sampler_MaskTex);
            half4 _MainTex_ST;
            float4 _Color;
            half4 _RendererColor;

            #if USE_SHAPE_LIGHT_TYPE_0
            SHAPE_LIGHT(0)
            #endif

            #if USE_SHAPE_LIGHT_TYPE_1
            SHAPE_LIGHT(1)
            #endif

            #if USE_SHAPE_LIGHT_TYPE_2
            SHAPE_LIGHT(2)
            #endif

            #if USE_SHAPE_LIGHT_TYPE_3
            SHAPE_LIGHT(3)
            #endif

            Varyings CombinedShapeLightVertex(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

#ifdef UNITY_INSTANCING_ENABLED
                v.positionOS = UnityFlipSprite(v.positionOS, unity_SpriteFlip);
#endif
                float3 sourceWS = TransformObjectToWorld(v.positionOS);
                float3 bentWS = GrassWindPosition(sourceWS, _Time.y);
                o.windPositionWS = sourceWS.xy;
                o.positionCS = TransformWorldToHClip(bentWS);
                #if defined(DEBUG_DISPLAY)
                o.positionWS = bentWS;
                #endif
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.lightingUV = half2(ComputeScreenPos(o.positionCS / o.positionCS.w).xy);

                o.color = v.color * _Color * _RendererColor;
#ifdef UNITY_INSTANCING_ENABLED
                o.color *= unity_SpriteColor;
#endif
                return o;
            }

            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/CombinedShapeLightShared.hlsl"

            half4 CombinedShapeLightFragment(Varyings i) : SV_Target
            {
                half4 main = i.color * SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                main.rgb *= GrassWindBrightness(i.windPositionWS, _Time.y);
                const half4 mask = SAMPLE_TEXTURE2D(_MaskTex, sampler_MaskTex, i.uv);
                SurfaceData2D surfaceData;
                InputData2D inputData;

                InitializeSurfaceData(main.rgb, main.a, mask, surfaceData);
                InitializeInputData(i.uv, i.lightingUV, inputData);

                return CombinedShapeLightShared(surfaceData, inputData);
            }
            ENDHLSL
        }

        Pass
        {
            Tags { "LightMode" = "NormalsRendering"}

            HLSLPROGRAM
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"

            #pragma vertex NormalsRenderingVertex
            #pragma fragment NormalsRenderingFragment

            // GPU Instancing
            #pragma multi_compile_instancing

            struct Attributes
            {
                float3 positionOS   : POSITION;
                float4 color        : COLOR;
                float2 uv           : TEXCOORD0;
                float4 tangent      : TANGENT;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4  positionCS      : SV_POSITION;
                half4   color           : COLOR;
                float2  uv              : TEXCOORD0;
                half3   normalWS        : TEXCOORD1;
                half3   tangentWS       : TEXCOORD2;
                half3   bitangentWS     : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            TEXTURE2D(_NormalMap);
            SAMPLER(sampler_NormalMap);
            half4 _NormalMap_ST;  // Is this the right way to do this?

            Varyings NormalsRenderingVertex(Attributes attributes)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(attributes);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

#ifdef UNITY_INSTANCING_ENABLED
                attributes.positionOS = UnityFlipSprite(attributes.positionOS, unity_SpriteFlip);
#endif
                o.positionCS = TransformWorldToHClip(GrassWindPosition(TransformObjectToWorld(attributes.positionOS), _Time.y));
                o.uv = TRANSFORM_TEX(attributes.uv, _NormalMap);
                o.color = attributes.color;
                o.normalWS = -GetViewForwardDir();
                o.tangentWS = TransformObjectToWorldDir(attributes.tangent.xyz);
                o.bitangentWS = cross(o.normalWS, o.tangentWS) * attributes.tangent.w;
#ifdef UNITY_INSTANCING_ENABLED
                o.color *= unity_SpriteColor;
#endif
                return o;
            }

            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/NormalsRenderingShared.hlsl"

            half4 NormalsRenderingFragment(Varyings i) : SV_Target
            {
                const half4 mainTex = i.color * SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                const half3 normalTS = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, i.uv));

                return NormalsRenderingShared(mainTex, normalTS, i.tangentWS.xyz, i.bitangentWS.xyz, i.normalWS.xyz);
            }
            ENDHLSL
        }

        Pass
        {
            Tags { "LightMode" = "UniversalForward" "Queue"="Transparent" "RenderType"="Transparent"}

            HLSLPROGRAM
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"

            #pragma vertex UnlitVertex
            #pragma fragment UnlitFragment

            // GPU Instancing
            #pragma multi_compile_instancing

            struct Attributes
            {
                float3 positionOS   : POSITION;
                float4 color        : COLOR;
                float2 uv           : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4  positionCS      : SV_POSITION;
                float4  color           : COLOR;
                float2  uv              : TEXCOORD0;
                #if defined(DEBUG_DISPLAY)
                float3  positionWS  : TEXCOORD2;
                #endif
                float2 windPositionWS : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_ST;
            float4 _Color;
            half4 _RendererColor;

            Varyings UnlitVertex(Attributes attributes)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(attributes);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

#ifdef UNITY_INSTANCING_ENABLED
                attributes.positionOS = UnityFlipSprite(attributes.positionOS, unity_SpriteFlip);
#endif
                float3 sourceWS = TransformObjectToWorld(attributes.positionOS);
                float3 bentWS = GrassWindPosition(sourceWS, _Time.y);
                o.windPositionWS = sourceWS.xy;
                o.positionCS = TransformWorldToHClip(bentWS);
                #if defined(DEBUG_DISPLAY)
                o.positionWS = bentWS;
                #endif
                o.uv = TRANSFORM_TEX(attributes.uv, _MainTex);
                o.color = attributes.color * _Color * _RendererColor;
#ifdef UNITY_INSTANCING_ENABLED
                o.color *= unity_SpriteColor;
#endif
                return o;
            }

            float4 UnlitFragment(Varyings i) : SV_Target
            {
                float4 mainTex = i.color * SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                mainTex.rgb *= GrassWindBrightness(i.windPositionWS, _Time.y);

                #if defined(DEBUG_DISPLAY)
                SurfaceData2D surfaceData;
                InputData2D inputData;
                half4 debugColor = 0;

                InitializeSurfaceData(mainTex.rgb, mainTex.a, surfaceData);
                InitializeInputData(i.uv, inputData);
                SETUP_DEBUG_DATA_2D(inputData, i.positionWS);

                if(CanDebugOverrideOutputColor(surfaceData, inputData, debugColor))
                {
                    return debugColor;
                }
                #endif

                return mainTex;
            }
            ENDHLSL
        }
    }

    Fallback "Sprites/Default"
}

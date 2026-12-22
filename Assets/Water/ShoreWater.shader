Shader "TidalResonance/ShoreWater"
{
    Properties
    {
        [PerRendererData] _MainTex("Water texture", 2D) = "white" {}
        _Color("Water tint", Color) = (0.76,0.94,1,1)
        _ReflectionTint("Reflection tint", Color) = (0.75,0.92,1,1)
        _Strength("Reflection strength", Range(0,1)) = 0.49
        _WaterDrop("Ground to water drop (projected units)", Range(0,1)) = 0.12
        _ReflectionScale("Reflected sprite height", Range(0.65,1)) = 0.92
        [ToggleUI] _BlueTileMask("Mask dry pixels in blue water tiles", Float) = 0
        _Reach("Fade distance (world units)", Range(0.05,5)) = 1.8
        _BankScale("Background sampling scale", Range(1,3)) = 1.45
        _Speed("Ripple speed", Range(0,5)) = 1
        _Amplitude("Ripple displacement", Range(0,0.1)) = 0.008
        _Frequency("Ripple frequency", Range(1,120)) = 48
        _Glint("Ripple highlights", Range(0,0.3)) = 0.045
        [HideInInspector] _Rows("Rows", 2D) = "black" {}
        [HideInInspector] _ProjectedSprites("Reflected sprites", 2D) = "black" {}
        [HideInInspector] _RendererColor("Renderer color", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "CanUseSpriteAtlas"="True" }
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        Cull Off
        ZWrite Off
        Pass
        {
            Tags { "LightMode"="Universal2D" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile USE_SHAPE_LIGHT_TYPE_0 __
            #pragma multi_compile USE_SHAPE_LIGHT_TYPE_1 __
            #pragma multi_compile USE_SHAPE_LIGHT_TYPE_2 __
            #pragma multi_compile USE_SHAPE_LIGHT_TYPE_3 __
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/LightingUtility.hlsl"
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
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/CombinedShapeLightShared.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            TEXTURE2D(_Rows); SAMPLER(sampler_Rows);
            TEXTURE2D(_TidalScene); SAMPLER(sampler_TidalScene);
            TEXTURE2D(_ProjectedSprites); SAMPLER(sampler_ProjectedSprites);
            float4 _TidalRect, _TidalView;
            float _TidalReady, _TidalCapturing;
            half4 _RendererColor;
            CBUFFER_START(UnityPerMaterial)
                float4 _Color, _ReflectionTint, _Area;
                float _Bank, _Grid, _StepY, _Strength, _Reach, _HasSprites;
                float _BankScale, _Speed, _Amplitude, _Frequency, _Glint;
                float _BlueTileMask, _WaterDrop;
            CBUFFER_END
            struct Varyings
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 world : TEXCOORD1;
                float2 lightUV : TEXCOORD2;
                half4 color : COLOR;
            };
            Varyings Vert(float3 vertex : POSITION, float2 uv : TEXCOORD0, half4 color : COLOR)
            {
                Varyings o;
                o.pos = TransformObjectToHClip(vertex);
                o.world = TransformObjectToWorld(vertex).xy;
                o.uv = uv;
                o.color = color * _RendererColor * _Color;
                o.lightUV = ComputeScreenPos(o.pos / o.pos.w).xy;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                clip(0.5 - _TidalCapturing);
                float2 p = i.world;
                float bank = _Bank;
                float bankWeight = 1;
                if (_Grid > .5)
                {
                    float2 cellUV = (p - _Area.xy) / _Area.zw;
                    float2 row = SAMPLE_TEXTURE2D_LOD(_Rows, sampler_Rows, cellUV, 0).rg;
                    bank += _Area.y + _StepY * (.5 + row.x / max(row.y, .0001));
                    bankWeight = smoothstep(0, .35, row.y);
                }
                float d = bank - p.y;
                float t = _Time.y * _Speed;
                float2 q = p * _Frequency;
                float a = sin(q.y + .13*q.x + 2.1*t + sin(.21*q.x - t));
                float b = sin(1.73*q.y - .22*q.x - 1.6*t);
                float wave = .65*a + .35*b;
                half4 tile = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                // The project's edge tiles also contain opaque grass and rock.
                // Use the untinted albedo, independent of day/night lighting.
                half wet = lerp(1, smoothstep(.025, .15, tile.b - tile.r), _Grid * _BlueTileMask);
                half4 baseCol = tile * i.color;
                baseCol.rgb += wet * _Glint * smoothstep(.64, .99, wave) * half3(.65,.92,1);
                float2 ripple = _Amplitude * float2(wave, b*.32)
                    * lerp(.38, 1.25, smoothstep(0, .8, d));
                half4 sprites = 0;
                if (_HasSprites > .5 && _TidalReady > .5)
                {
                    // Distort only the projected image. Neither axis depends on the shore.
                    float2 offset = float2(ripple.x, -ripple.y);
                    float2 spriteUV = (p + offset - _TidalView.xy) / _TidalView.zw + .5;
                    float2 border = saturate(min(spriteUV, 1-spriteUV) * 160);
                    float mask = wet * lerp(step(0,d), 1, _Grid) * border.x * border.y;
                    sprites = SAMPLE_TEXTURE2D(_ProjectedSprites, sampler_ProjectedSprites, spriteUV) * (_Strength * mask);
                    baseCol.rgb = baseCol.rgb * (1 - sprites.a) + sprites.rgb * _ReflectionTint.rgb;
                }
                SurfaceData2D surface;
                InputData2D inputData;
                InitializeSurfaceData(baseCol.rgb, baseCol.a, half4(1,1,1,1), surface);
                InitializeInputData(i.uv, i.lightUV, inputData);
                half4 water = CombinedShapeLightShared(surface, inputData);
                float2 mirror = float2(p.x + ripple.x, bank + max(0, d*_BankScale + ripple.y));
                float2 uv = (mirror - _TidalRect.xy) / max(_TidalRect.zw, .0001) + .5;
                half4 reflected = SAMPLE_TEXTURE2D(_TidalScene, sampler_TidalScene, uv);
                float fade = step(0,d) * (1 - smoothstep(_Reach*.48, _Reach, d));
                float2 edge = saturate(min(uv, 1-uv)*80);
                float weight = wet * _TidalReady * _Strength * fade * bankWeight * edge.x * edge.y * (1 - sprites.a);
                water.rgb = water.rgb * (1 - weight*reflected.a) + reflected.rgb * _ReflectionTint.rgb * weight;
                return water;
            }
            ENDHLSL
        }
        Pass
        {
            Name "ReflectSprite"
            Tags { "LightMode"="ShoreSprite" }
            ZTest Always
            HLSLPROGRAM
            #pragma vertex ProjectSprite
            #pragma fragment ShadeSprite
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            float4 _TidalView, _TidalProjection;
            float _ReflectionScale;
            struct SpriteVaryings
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float depth : TEXCOORD1;
                half4 color : COLOR;
            };
            SpriteVaryings ProjectSprite(float3 vertex : POSITION, float2 uv : TEXCOORD0, half4 color : COLOR)
            {
                SpriteVaryings o;
                float2 world = TransformObjectToWorld(vertex).xy;
                // The sprite's base encodes ground position in this orthographic view.
                float aboveFoot = world.y - _TidalProjection.x;
                o.depth = aboveFoot + _TidalProjection.y;
                world.y = _TidalProjection.x - 2 * _TidalProjection.y - aboveFoot * _ReflectionScale;
                float2 clipXY = (world - _TidalView.xy) * 2 / _TidalView.zw;
                #if UNITY_UV_STARTS_AT_TOP
                    clipXY.y = -clipXY.y;
                #endif
                o.pos = float4(clipXY, .5, 1);
                o.uv = uv;
                o.color = color;
                return o;
            }
            half4 ShadeSprite(SpriteVaryings i) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv) * i.color;
                float reach = _TidalProjection.z;
                c.a *= step(0, i.depth) * (1 - smoothstep(reach*.12, reach*.78, i.depth));
                return c;
            }
            ENDHLSL
        }
        Pass
        {
            Name "ReflectTile"
            Tags { "LightMode"="ShoreTile" }
            ZTest Always
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ProjectTile
            #pragma fragment ShadeTile
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_ShoreArt); SAMPLER(sampler_ShoreArt);
            float4 _TidalView, _TidalProjection, _ShoreBounds;
            float _ReflectionScale;
            struct TileVaryings
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float depth : TEXCOORD1;
            };
            TileVaryings ProjectTile(uint id : SV_VertexID)
            {
                TileVaryings o;
                uint index = id < 3 ? id : 6 - id;
                o.uv = float2(index & 1, index >> 1);
                // The CPU silhouette starts at the top row.
                float2 world = _ShoreBounds.xy + o.uv * _ShoreBounds.zw * float2(1,-1);
                float aboveFoot = world.y - _TidalProjection.x;
                o.depth = aboveFoot + _TidalProjection.y;
                world.y = _TidalProjection.x - 2 * _TidalProjection.y - aboveFoot * _ReflectionScale;
                float2 pos = (world - _TidalView.xy) * 2 / _TidalView.zw;
                #if UNITY_UV_STARTS_AT_TOP
                    pos.y = -pos.y;
                #endif
                o.pos = float4(pos,.5,1);
                return o;
            }
            half4 ShadeTile(TileVaryings i) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_ShoreArt, sampler_ShoreArt, i.uv);
                float reach = _TidalProjection.z;
                c.a *= step(0,i.depth) * (1-smoothstep(reach*.12, reach*.78, i.depth));
                return c;
            }
            ENDHLSL
        }
    }
}

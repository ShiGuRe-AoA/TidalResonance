Shader "Hidden/TidalResonance/HeightLightPreview"
{
    Properties
    {
        _MainTex ("World height field", 2D) = "black" {}
        _Receivers ("Projected surfaces", 2D) = "black" {}
        _Normals ("World normals", 2D) = "gray" {}
        _Owners ("Solid and canopy owners", 2D) = "black" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex, _Receivers, _Owners, _Normals;
            float4 _Viewport; // origin and size inside the padded height field
            float4 _Field;    // inverse world size, max height, world units per texel
            float4 _Sun;      // direction towards sun, elevation slope, normalized angle
            float4 _Control;  // shadow strength, fog density, debug mode

            float Visibility(float2 start, float z, int budget, float receiverId)
            {
                float bias = 1.25 * _Field.w;
                if (z + bias >= _Field.z || _Sun.w >= .9999) return 1;
                float2 delta = _Sun.xy * _Field.xy;
                float2 edge = lerp(start, 1 - start, step(0, delta)) / max(abs(delta), .000001);
                float reach = min((_Field.z - z) / _Sun.z, min(edge.x, edge.y));
                if (reach <= 0) return 1;
                // Uniform sub-texel steps prevent distant walls from being
                // sampled in widely spaced bands at grazing light angles.
                int steps = clamp((int)ceil(reach / (.8 * _Field.w)), 1, budget);
                float stride = reach / steps;
                float visibility = 1;
                [loop]
                for (int s = 0; s < steps; ++s)
                {
                    float dist = (s + .5) * stride;
                    float2 uv = start + delta * dist;
                    float4 segment = tex2Dlod(_MainTex, float4(uv, 0, 0));
                    float ray = z + _Sun.z * dist + bias;
                    float softness = max(_Field.w, dist * .042);
                    // An overhang only occludes light passing through its
                    // vertical span. Grounded walls have a zero lower bound.
                    float solid = saturate((segment.r - ray) / softness);
                    if (segment.a > 0) solid = min(solid, saturate((ray - segment.a) / softness));
                    float leaves = saturate(min(ray - segment.g, segment.b - ray) / softness);
                    // A sprite's estimated footprint can cross its own visible
                    // face. Retain occlusion from other objects and from both
                    // layers for ground and air (ID zero).
                    if (receiverId > 0)
                    {
                        float2 ids = tex2Dlod(_Owners, float4(uv, 0, 0)).rg;
                        if (ids.x == receiverId) solid = 0;
                        if (ids.y == receiverId) leaves = 0;
                    }
                    visibility = min(visibility, 1 - max(solid, leaves * .89));
                    if (visibility <= 0) break;
                }
                return visibility;
            }

            float4 frag(v2f_img input) : SV_Target
            {
                float2 uv = _Viewport.xy + _Viewport.zw * input.uv;
                float4 field = tex2D(_MainTex, uv);
                if (_Control.z == 1)
                {
                    float height = max(field.r, field.b) / _Field.z;
                    return float4(height.xxx, 1);
                }

                // The isolated shadow view includes the footprint hidden
                // behind sprites, matching the HTML ground projection.
                if (_Control.z == 7)
                {
                    float ground = Visibility(uv, 0, 384, 0);
                    return float4(ground.xxx, 1);
                }

                float4 receiver = tex2D(_Receivers, input.uv);
                float2 baseUV = uv - float2(0, receiver.g * _Field.y);
                float z = receiver.r;
                float3 N = tex2D(_Normals, input.uv).xyz * 2 - 1;
                if (_Control.z == 5) return float4(receiver.a > 0 ? N * .5 + .5 : float3(0,0,0), 1);
                if (_Control.z == 6) return float4((z / _Field.z).xxx, 1);
                float lit = Visibility(baseUV, z, 384, receiver.a);
                float3 L = normalize(float3(_Sun.xy, _Sun.z));
                if (receiver.a > 0) lit *= saturate(dot(L, normalize(N)));
                if (_Control.z == 2) return float4(lit.xxx, 1);

                float air = 0;
                if (_Control.y > 0)
                {
                    // Follow a slanted viewing ray from the receiver into the
                    // foreground. Only integrate air above the visible surface.
                    [unroll]
                    for (int n = 0; n < 4; ++n)
                    {
                        float dz = (_Field.z - z) * ((n + .5) / 4.0);
                        float2 q = baseUV - float2(0, dz * _Field.y);
                        float4 cell = tex2Dlod(_MainTex, float4(q, 0, 0));
                        if ((cell.r < z + dz || cell.a > z + dz) && (cell.b < z + dz || cell.g > z + dz))
                            air += .25 * Visibility(q, z + dz, 80, 0);
                    }
                }
                air *= (1 - z / _Field.z) * _Control.y;
                float3 sunColor = lerp(float3(1,.59,.24), float3(1,.95,.81), _Sun.w);
                if (_Control.z == 3) return float4(sunColor * air, 1);

                // Straight-alpha Scene view overlay. The original scene color
                // and all renderer materials are untouched.
                float dark = (1 - lit) * _Control.x;
                float bright = saturate(air * .38 + lit * .055);
                float alpha = dark * (1 - bright) + bright;
                float3 color = lerp(float3(.034,.052,.11) * dark, sunColor, bright);
                return float4(color / max(.0001, alpha), alpha);
            }
            ENDCG
        }
        // Draw only covered texels. Transparent tiles must not erase other
        // sprites already rendered into this building's silhouette.
        Pass
        {
            Name "Silhouette"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment mask
            #include "UnityCG.cginc"

            sampler2D _MaskSprite;
            float _MaskAlpha;
            half4 mask(v2f_img input) : SV_Target
            {
                float4 pixel = tex2D(_MaskSprite, input.uv);
                clip(min(pixel.a - .5, pixel.a * _MaskAlpha - .2));
                // Match HTML palette bins even in a linear-colour project.
                #ifndef UNITY_COLORSPACE_GAMMA
                pixel.rgb = LinearToGammaSpace(pixel.rgb);
                #endif
                return pixel;
            }
            ENDCG
        }
    }
    Fallback Off
}

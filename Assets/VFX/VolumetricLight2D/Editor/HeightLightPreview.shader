Shader "Hidden/TidalResonance/HeightLightPreview"
{
    Properties
    {
        _MainTex ("World height field", 2D) = "black" {}
        _Receivers ("Projected surfaces", 2D) = "black" {}
        _Normals ("World normals", 2D) = "gray" {}
        _Owners ("Solid and canopy owners", 2D) = "black" {}
        _ShadowMask ("Filtered visibility", 2D) = "white" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
            #include "UnityCG.cginc"

            sampler2D _MainTex, _Receivers, _Owners, _Normals;
            float4 _Viewport; // origin and size inside the padded height field
            float4 _Field;    // inverse world size, max height, world units per texel
            float4 _Sun;      // direction towards sun, elevation slope, normalized angle
            float4 _Control;  // shadow strength, fog density, debug mode, penumbra
            static const int MaxRadius = 16;

            // Return visibility and travel to the strongest blocker. For
            // equally opaque hits prefer the nearest one to preserve contact.
            float2 Visibility(float2 start, float z, int budget, float receiverId)
            {
                float bias = 1.25 * _Field.w;
                if (z + bias >= _Field.z || _Sun.w >= .9999) return float2(1, 0);
                float2 delta = _Sun.xy * _Field.xy;
                float2 edge = lerp(start, 1 - start, step(0, delta)) / max(abs(delta), .000001);
                float reach = min((_Field.z - z) / _Sun.z, min(edge.x, edge.y));
                if (reach <= 0) return float2(1, 0);
                // Uniform sub-texel steps prevent distant walls from being
                // sampled in widely spaced bands at grazing light angles.
                int steps = clamp((int)ceil(reach / (.8 * _Field.w)), 1, budget);
                float stride = reach / steps;
                float2 hit = float2(1, 0);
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
                    float visibility = 1 - max(solid, leaves * .89);
                    if (visibility < hit.x) hit = float2(visibility, dist);
                    if (hit.x <= 0) break;
                }
                return hit;
            }
        ENDCG
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment frag

            sampler2D _ShadowMask;

            float Shadow(float2 uv, float2 start, float z, float owner)
            {
                if (_Control.w > 0) return tex2Dlod(_ShadowMask, float4(uv, 0, 0)).r;
                return Visibility(start, z, 384, owner).x;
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
                    float ground = Shadow(input.uv, uv, 0, 0);
                    return float4(ground.xxx, 1);
                }

                float4 receiver = tex2D(_Receivers, input.uv);
                float2 baseUV = uv - float2(0, receiver.g * _Field.y);
                float z = receiver.r;
                float3 N = tex2D(_Normals, input.uv).xyz * 2 - 1;
                if (_Control.z == 5) return float4(receiver.a > 0 ? N * .5 + .5 : float3(0,0,0), 1);
                if (_Control.z == 6) return float4((z / _Field.z).xxx, 1);
                float lit = Shadow(input.uv, baseUV, z, receiver.a);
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
                            air += .25 * Visibility(q, z + dz, 80, 0).x;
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
        Pass
        {
            Name "ShadowMask"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment shadowMask

            float4 _Receivers_TexelSize;

            float4 shadowMask(v2f_img input) : SV_Target
            {
                float4 receiver = _Control.z == 7 ? 0 : tex2D(_Receivers, input.uv);
                float2 start = _Viewport.xy + _Viewport.zw * input.uv - float2(0, receiver.g * _Field.y);
                float2 hit = Visibility(start, receiver.r, 384, receiver.a);
                float pixels = hit.y * _Field.x * _Receivers_TexelSize.z / _Viewport.z;
                float radius = _Control.w * min(MaxRadius, .85 + pixels * .095);
                return float4(hit.x, hit.x < 1 ? radius : 0, receiver.a, 1);
            }
            ENDCG
        }
        Pass
        {
            Name "Penumbra"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment filterShadow

            float2 _BlurAxis;

            float4 filterShadow(v2f_img input) : SV_Target
            {
                float4 center = tex2D(_MainTex, input.uv);
                float radius = center.g;
                // Lit pixels have no blocker. Borrow the radius of a nearby
                // shadow only if its penumbra can actually reach this pixel.
                int limit = (int)ceil(MaxRadius * _Control.w);
                [loop]
                for (int j = 1; j <= limit; j++)
                {
                    float2 d = _BlurAxis * j;
                    float4 a = tex2Dlod(_MainTex, float4(input.uv - d, 0, 0));
                    float4 b = tex2Dlod(_MainTex, float4(input.uv + d, 0, 0));
                    if (a.b == center.b && a.g >= j) radius = max(radius, a.g);
                    if (b.b == center.b && b.g >= j) radius = max(radius, b.g);
                }
                if (radius < .5) return center;
                // Filter visibility only. Normals, albedo and air scattering
                // are evaluated independently in the final composite.
                float sum = center.r, total = 1;
                int taps = (int)ceil(radius);
                [loop]
                for (int k = 1; k <= taps; k++)
                {
                    float2 d = _BlurAxis * k;
                    float w = exp2(-4 * k * k / (radius * radius)) * saturate(radius + 1 - k);
                    float4 a = tex2Dlod(_MainTex, float4(input.uv - d, 0, 0));
                    float4 b = tex2Dlod(_MainTex, float4(input.uv + d, 0, 0));
                    if (a.b == center.b) { sum += a.r * w; total += w; }
                    if (b.b == center.b) { sum += b.r * w; total += w; }
                }
                return float4(sum / total, radius, center.b, 1);
            }
            ENDCG
        }
    }
    Fallback Off
}

Shader "Hidden/TidalResonance/HeightLightPreview"
{
    Properties
    {
        _MainTex ("World height field", 2D) = "black" {}
        _Receivers ("Projected surfaces", 2D) = "black" {}
        _Normals ("World normals", 2D) = "gray" {}
        _Owners ("Solid and canopy owners", 2D) = "black" {}
        _ShadowMask ("Filtered visibility", 2D) = "white" {}
        _AirMask ("Sunlit fraction of air", 2D) = "black" {}
        _RayFog ("Local fog density", 2D) = "black" {}
        _ShaftLight ("In-scattered sunlight", 2D) = "black" {}
        _Openings ("Cloud transmission on ground plane", 2D) = "white" {}
        _MapMask ("Map coverage", 2D) = "white" {}
        _GrassOffsets ("Grass root offsets and tips", 2D) = "black" {}
        _LightRamp ("OKLab color and tone", 2D) = "white" {}
        [HideInInspector] _GradeA ("Current time LUT", 3D) = "" {}
        [HideInInspector] _GradeB ("Next time LUT", 3D) = "" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
            #include "UnityCG.cginc"

            sampler2D _MainTex, _Receivers, _Owners, _Normals;
            sampler2D _MovingHeight, _MovingOwner;
            float _Moving;
            float4 _Viewport; // origin and size inside the padded height field
            float4 _Field;    // inverse world size, max height, world units per texel
            float4 _Sun;      // direction towards sun, elevation slope, normalized angle
            float4 _Control;  // shadow strength, fog density, debug mode, penumbra
            float2 _BlurAxis;
            sampler2D _WeatherMap;
            sampler2D _MapMask;
            float4 _MapUV;
            float _HasSurge, _HasCreek;
            float4 _FloodProfile; // front, scaled linear/quadratic rise, final cover

            // Negative blue encodes water and foam. A creek is a ground tile
            // and must never override an elevated receiver such as a bridge.
            bool IsWater(float2 uv, float4 receiver)
            {
                if (receiver.b < 0) return true;
                if (_HasCreek == 0 || receiver.a != 0) return false;
                float2 p = _MapUV.xy + uv * _MapUV.zw;
                return all(p >= 0) && all(p < 1) && tex2Dlod(_MapMask, float4(p,0,0)).g > .5;
            }

            float MapCoverage(float2 uv)
            {
                float2 p = _MapUV.xy + uv * _MapUV.zw;
                if (_HasSurge > 0 && tex2Dlod(_Receivers, float4(uv,0,0)).b < 0) return 1;
                if (any(p < 0) || any(p >= 1)) return 0;
                return tex2Dlod(_MapMask, float4(p, 0, 0)).r;
            }
            float3 _AmbientGain, _CloudGain;
            float _DayExposure;
            float4 _CloudFill; // overcast ambient, sky fill, clear and overcast far softness
            float4 _Penumbra; // clear/overcast contact softness, then far distances in world units
            float2 _ShadowStrength; // contact strength, far/contact ratio

            float ShadowProgress(float travel, float weather)
            {
                float distanceToCaster = travel * sqrt(1 + _Sun.z * _Sun.z);
                return saturate(distanceToCaster / max(lerp(_Penumbra.z, _Penumbra.w, weather), .0001));
            }

            float ShadowVisibility(float visibility, float t)
            {
                if (_ShadowStrength.x <= 0) return 1;
                return lerp(visibility, 1, t * (1 - _ShadowStrength.y));
            }
            float _WeatherDifference;
            float ZoneWeight(float2 uv) { return tex2Dlod(_WeatherMap, float4(uv, 0, 0)).r; }
            float WeatherWeight(float2 uv) { return ZoneWeight(uv) * _WeatherDifference; }
            static const int MaxRadius = 16;

            // Each additional 0.08 world units of dense foliage halves direct light.
            static const float LeafHalfDistance = .08;

            float2 Occlusion(float4 segment, float ray, float softness, float2 ids, float3 ignored,
                             float halfRise, sampler2D field, float2 uv, float2 neighbour)
            {
                float solid = saturate((segment.r - ray) / softness);
                if (segment.a > 0)
                {
                    float depth = min(segment.r - ray, ray - segment.a);
                    float span = 0;
                    [branch] if (halfRise > 0 && depth > -halfRise)
                    {
                        // A single isolated row (e.g. the rim of an eave) must
                        // not turn into an opaque strip at steep sun angles.
                        float a = tex2Dlod(field, float4(uv - neighbour, 0, 0)).r;
                        float b = tex2Dlod(field, float4(uv + neighbour, 0, 0)).r;
                        if (max(a, b) >= segment.a - _Field.w) span = halfRise;
                    }
                    solid = saturate((depth + span) / softness);
                }
                float leaves = segment.g < 0 ? 0 : saturate(min(ray - segment.g, segment.b - ray) / softness);
                // A wall meets the underside of both signed roof bodies.
                // Their filled ground intervals must not darken that facade.
                if (ignored.x != 0)
                {
                    if (any(ids.xxx == ignored)) solid = 0;
                    if (ids.y == ignored.x) leaves = 0;
                }
                if (segment.g < 0 && (ignored.x == 0 || ids.y != ignored.x))
                {
                    float baseZ = -1 - segment.g;
                    float gap = baseZ > 0 ? min(ray - baseZ, segment.b - ray) : segment.b - ray;
                    solid = max(solid, saturate((gap + halfRise) / softness));
                }
                return float2(solid, leaves);
            }

            // Normal alpha is 0 for other objects, 1/3 for a facade,
            // 2/3 for a lower awning and 1 for the main roof.
            float3 ShadowOwners(float id, float surface)
            {
                bool attached = surface > .25 && surface < .75;
                // The shared facade is an internal fill for either half.
                return float3(id, attached ? -id : id, abs(id) + .5);
            }

            #if defined(TR_HEIGHT_SKIP) || defined(TR_AIR_SKIP)
            sampler2D _Top4, _Top16;
            float4 _GridSize; // source dimensions and inverse dimensions

            // Batch lengths limit the span to less than one tile per axis.
            // The four corners cover all touched tiles, even on diagonals.
            bool ClearBatch(sampler2D tops, float block, float2 first, float2 last, float ray)
            {
                float2 size = _GridSize.xy / block;
                // Include either neighbour when a point sample rounds onto a
                // tile boundary. The batch has a full texel of spare span.
                float2 pad = .01 * _GridSize.zw;
                float2 a = (floor((min(first, last) - pad) * size) + .5) / size;
                float2 b = (floor((max(first, last) + pad) * size) + .5) / size;
                float h = max(tex2Dlod(tops, float4(a, 0, 0)).r, tex2Dlod(tops, float4(b, 0, 0)).r);
                h = max(h, tex2Dlod(tops, float4(a.x, b.y, 0, 0)).r);
                h = max(h, tex2Dlod(tops, float4(b.x, a.y, 0, 0)).r);
                return h <= ray;
            }
            #endif

            // Solids use first contact for distance and peak coverage for opacity. Foliage attenuates
            // along the ray, using its mean distance for the penumbra.
            float2 Visibility(float2 start, float z, int budget, float3 ignored)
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
                // At high sun one horizontal step can cross an entire elevated
                // shell. Test its vertical interval rather than just the midpoint.
                float halfRise = budget == 384 ? (.5 * stride * _Sun.z + _Field.w) * smoothstep(1, 2, _Sun.z) : 0;
                float2 neighbour = (abs(_Sun.x) > abs(_Sun.y) ? float2(1, 0) : float2(0, 1)) * _Field.xy * _Field.w;
                float2 hit = float2(1, 0);
                float2 foliage = 0; // total coverage, coverage-weighted distance
                int s = 0;
                #if defined(TR_HEIGHT_SKIP) || defined(TR_AIR_SKIP)
                #if defined(TR_AIR_SKIP)
                const bool skipBlocks = true;
                #else
                // Keep the main pass's single-sample reconstruction fallback unchanged.
                bool skipBlocks = budget == 384;
                #endif
                // At grazing angles the step budget can stretch the stride.
                // Count original sample intervals, keeping a one-texel margin.
                float cellsPerStep = max(abs(_Sun.x), abs(_Sun.y)) * stride / _Field.w;
                int coarse = 1 + (int)(15 / max(1.0, cellsPerStep));
                int fine = 1 + (int)(3 / max(1.0, cellsPerStep));
                [loop] while (s < steps)
                {
                    if (skipBlocks)
                    {
                        float d = (s + .5) * stride;
                        float2 first = start + delta * d;
                        float lower = z + _Sun.z * d + bias - halfRise;
                        if (coarse >= 4 && s + coarse <= steps && ClearBatch(_Top16, 16, first,
                            start + delta * ((s + coarse - .5) * stride), lower))
                        {
                            s += coarse;
                            continue;
                        }
                        if (fine >= 2 && s + fine <= steps && ClearBatch(_Top4, 4, first,
                            start + delta * ((s + fine - .5) * stride), lower))
                        {
                            s += fine;
                            continue;
                        }
                    }
                    int end = skipBlocks ? min(s + 4, steps) : steps;
                #else
                    int end = steps;
                #endif
                [loop] for (; s < end; ++s)
                {
                    float dist = (s + .5) * stride;
                    float2 uv = start + delta * dist;
                    float4 segment = tex2Dlod(_MainTex, float4(uv, 0, 0));
                    float ray = z + _Sun.z * dist + bias;
                    float softness = max(_Field.w, dist * .042);
                    float2 ids = ignored.x != 0 ? tex2Dlod(_Owners, float4(uv, 0, 0)).rg : 0;
                    float2 blocked = Occlusion(segment, ray, softness, ids, ignored, halfRise, _MainTex, uv, neighbour);
                    float2 bottom = segment.ag; // solid underside and canopy base
                    if (segment.g < 0 && ray < segment.a) bottom.x = -1 - segment.g;
                    if (_Moving > 0)
                    {
                        float4 moving = tex2Dlod(_MovingHeight, float4(uv, 0, 0));
                        float2 other = ignored.x != 0 ? tex2Dlod(_MovingOwner, float4(uv, 0, 0)).rg : 0;
                        float2 dynamicBlock = Occlusion(moving, ray, softness, other, ignored, halfRise, _MovingHeight, uv, neighbour);
                        float movingBase = moving.g < 0 && ray < moving.a ? -1 - moving.g : moving.a;
                        bottom.x = dynamicBlock.x > blocked.x ? movingBase : bottom.x;
                        bottom.y = dynamicBlock.y > blocked.y ? moving.g : bottom.y;
                        blocked = max(blocked, dynamicBlock);
                    }
                    // Measure from the receiver to the start of the hit interval.
                    // The bias and steep-ray padding can hit an elevated shell early.
                    // Its underside still bounds the distance along the actual light ray.
                    float2 travel = max(s * stride, (bottom - z) / max(_Sun.z, .000001));
                    float visibility = 1 - blocked.x;
                    if (hit.x == 1 && visibility < 1) hit.y = travel.x;
                    hit.x = min(hit.x, visibility);
                    if (hit.x <= 0) return hit;
                    // Static and moving masks cover the same step. Count it once.
                    foliage += blocked.y * float2(1, travel.y);
                }
                #if defined(TR_HEIGHT_SKIP) || defined(TR_AIR_SKIP)
                }
                #endif
                if (foliage.x > 0)
                {
                    // Stride is horizontal. Include the vertical travel so the
                    // extinction depends on world length, not the sample count.
                    float path = foliage.x * stride * sqrt(1 + _Sun.z * _Sun.z);
                    float transmission = exp2(-path / LeafHalfDistance);
                    float leafShadow = hit.x * (1 - transmission);
                    float totalShadow = (1 - hit.x) + leafShadow;
                    hit.y = lerp(hit.y, foliage.y / foliage.x, leafShadow / max(totalShadow, .000001));
                    hit.x *= transmission;
                }
                return hit;
            }

            float AirVisibility(float2 q, float h, int budget)
            {
                if (h > _Field.z) return 1;
                float4 cell = tex2Dlod(_MainTex, float4(q, 0, 0));
                bool empty = (cell.r < h || cell.a > h) && (cell.b < h || cell.g > h);
                if (_Moving > 0)
                {
                    float4 moving = tex2Dlod(_MovingHeight, float4(q, 0, 0));
                    empty = empty && (moving.r < h || moving.a > h) && (moving.b < h || moving.g > h);
                }
                return empty ? Visibility(q, h, budget, 0).x : 0;
            }

            float AirSample(float2 baseUV, float z, float fraction)
            {
                float dz = (_Field.z - z) * fraction;
                return AirVisibility(baseUV - float2(0, dz * _Field.y), z + dz, 80);
            }

            sampler2D _RayFog;
            float4 _RayBounds, _RayCloud; // world bounds; cover, travel, daylight, shaft strength
            sampler2D _GrassOffsets;
            float3 _GrassParams; // repeats per unit (zero disables), world units per pixel, tip transmission

            bool GrassTile(float2 uv)
            {
                float2 p = _MapUV.xy + uv * _MapUV.zw;
                if (any(p < 0) || any(p >= 1)) return false;
                return abs(tex2Dlod(_MapMask, float4(p,0,0)).g - .25) < .01;
            }

            // Return a world-space offset to the root and a transmission mask.
            // Never borrow visibility from an object, water or off-screen texel.
            float3 GrassRoot(float2 uv, float2 world, float4 receiver)
            {
                if (_GrassParams.x == 0 || receiver.a != 0 || receiver.b < 0) return 0;
                if (!GrassTile(uv)) return 0;
                float3 blade = tex2Dlod(_GrassOffsets, float4(world * _GrassParams.x,0,0)).rgb;
                float2 offset = (round(blade.rg * 255) - 128) * _GrassParams.y;
                if (any(offset != 0))
                {
                    float2 root = uv + offset / _RayBounds.zw;
                    if (any(root < 0) || any(root >= 1) || !GrassTile(root)) return 0;
                    float4 r = tex2Dlod(_Receivers, float4(root,0,0));
                    if (r.a != 0 || r.b < 0) return 0;
                }
                return float3(offset, blade.b * _GrassParams.z);
            }
            float4 _CloudScale; // max scale, lateral radius, variation, fine frequency
            float _CloudDetailFrequency;
            float4 _CloudProjection; // xy: slope between layers, zw: slope below the low clouds
            float _RayFogGain, _RayClear, _RaySoftness, _ShaftFootSoftness, _FogExtinction;
            float4 _RayFogBounds;
            float2 _LayerHeights; // lower cloud, fog ceiling

            // Eight height intervals, each with four evenly spaced aperture samples.
            static const int ShaftLayers = 8;
            float2 ShaftStep(float span, float2 size)
            {
                return (_CloudProjection.zw + float2(0, 1)) * (span / (4 * ShaftLayers)) / size;
            }

            float CloudHash(float2 p)
            {
                float3 q = frac(p.xyx * float3(.1031, .1030, .0973));
                q += dot(q, q.yzx + 33.33);
                return frac((q.x + q.y) * q.z);
            }

            float CloudNoise(float2 p)
            {
                float2 i = floor(p), t = smoothstep(0, 1, frac(p));
                return lerp(lerp(CloudHash(i), CloudHash(i + float2(1,0)), t.x),
                            lerp(CloudHash(i + float2(0,1)), CloudHash(i + 1), t.x), t.y);
            }

            float LayerDensity(float2 p)
            {
                float2 q = float2(.8 * p.x - .6 * p.y, .6 * p.x + .8 * p.y);
                // Each layer already has its own advected coordinates. Vary weights,
                // never divide world position by a spatially varying scale.
                float2 weights = float2(.60, .28);
                UNITY_BRANCH
                if (_CloudScale.z > 0)
                {
                    float field = CloudNoise(p * .48 + float2(43.7, 91.3));
                    float fine = lerp(.10, .78, smoothstep(.22, .78, field));
                    weights = lerp(weights, float2(.88 - fine, fine), _CloudScale.z);
                }
                float density = weights.x * CloudNoise(p) + weights.y * CloudNoise(q * _CloudScale.w + 8)
                              + .12 * CloudNoise(p * _CloudDetailFrequency + 3);
                return density + 1.42 * _RayCloud.x - 1.21;
            }

            float2 CloudDepths(float2 density, float softness)
            {
                float width = lerp(.045, .205, softness);
                return smoothstep(-width, width, density);
            }

            float GroundWeight(float h)
            {
                return saturate(1 - h / _LayerHeights.x);
            }

            static const float2 HighWind = float2(.68, .11);
            static const float2 LowWind = float2(1.48, -.33);

            float2 CloudDensities(float2 upper, float2 lower)
            {
                upper -= _RayCloud.y * HighWind;
                lower -= _RayCloud.y * LowWind;
                // Scale after wind displacement to keep velocity in world units.
                return float2(LayerDensity(upper / (8 * _CloudScale.x) + float2(17.2, 6.4)),
                              LayerDensity(lower / (4.6 * _CloudScale.x) + float2(3.7, 23.1)));
            }

            float CloudTransmission(float2 world, float z)
            {
                if (_RayCloud.x <= 0) return 1;
                if (_RayCloud.x >= 1) return 0;
                // Trace back to the moving aperture. At the low cloud plane
                // changing the shaft angle causes zero displacement.
                float2 lower = world + _CloudProjection.zw * (_LayerHeights.x - z);
                float2 upper = lower + _CloudProjection.xy * 4;
                float2 depths = CloudDepths(CloudDensities(upper, lower), lerp(_RaySoftness, _ShaftFootSoftness, GroundWeight(z)));
                if (z >= _LayerHeights.x + 4) depths.x = 0;
                if (z >= _LayerHeights.x) depths.y = 0;
                return exp(-3.6 * (depths.x + depths.y));
            }

            float LocalMist(float2 p, float lod = 0)
            {
                float2 uv = (p - _RayFogBounds.xy) / _RayFogBounds.zw;
                if (any(uv < 0) || any(uv > 1)) return 0;
                return tex2Dlod(_RayFog, float4(uv, 0, lod)).r;
            }

            // Integrate the incoming solar path, independently of the viewer's path.
            float FogTransmission(float2 world, float z)
            {
                float span = _LayerHeights.y - z;
                if (span <= 0 || _FogExtinction <= 0) return 1;
                float2 delta = _Sun.xy * (span / _Sun.z);
                float opticalDepth = 0;
                [unroll]
                for (int n = 0; n < 5; n++)
                    opticalDepth += LocalMist(world + delta * ((n + .5) / 5));
                float distanceInFog = length(float3(delta, span));
                return exp(-_FogExtinction * opticalDepth * distanceInFog / 5);
            }

            float4 FilterPenumbra(sampler2D source, float2 uv, float2 axis, float softness)
            {
                float4 center = tex2Dlod(source, float4(uv,0,0));
                float radius = center.g;
                // Lit pixels have no blocker. Borrow the radius of a nearby
                // shadow only if its penumbra can actually reach this pixel.
                // Preserve the local contact radius in both passes, even if it
                // is zero. Only originally lit pixels need to borrow a radius.
                int limit = center.a > 0 ? 0 : (int)ceil(MaxRadius * softness);
                [loop]
                for (int j = 1; j <= limit; j++)
                {
                    float2 d = axis * j;
                    float4 a = tex2Dlod(source, float4(uv - d, 0, 0));
                    float4 b = tex2Dlod(source, float4(uv + d, 0, 0));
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
                    float2 d = axis * k;
                    float w = exp2(-4 * k * k / (radius * radius)) * saturate(radius + 1 - k);
                    float4 a = tex2Dlod(source, float4(uv - d, 0, 0));
                    float4 b = tex2Dlod(source, float4(uv + d, 0, 0));
                    if (a.b == center.b) { sum += a.r * w; total += w; }
                    if (b.b == center.b) { sum += b.r * w; total += w; }
                }
                return float4(sum / total, radius, center.b, center.a);
            }

            sampler2D _TRPointSource, _PointField;
            float4 _PointRect;  // projected centre, half extents
            float4 _PointLight; // ground XY, height, radius
            float4 _PointCone; // forward XY, cosine of outer angle, inverse fade width
            float4 _PointColor; // linear radiance, shadow strength
            float4 _PointCore;  // radius, emission, fog scattering, fixture ID

            float4 _PointShadow; // far strength, transition distance, contact and far softness
            float4 _PointWindow; // lower corner and size in camera UV
            float4 _PointFilter; // mask texel XY, source radius in pixels
            float _PointDebug, _PointMistLod, _PointSupportLimit;
            sampler2D _TRPointMask, _TRPointHorizontal;

            struct PointVertexData
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            PointVertexData PointQuad(uint id, bool local)
            {
                uint index = id < 3 ? id : 6 - id;
                float2 corner = float2(index & 1, index >> 1);
                float2 world = _PointRect.xy + (corner * 2 - 1) * _PointRect.zw;
                PointVertexData o;
                o.uv = local ? corner : (world - _RayBounds.xy) / _RayBounds.zw;
                o.pos = float4(o.uv * 2 - 1, 0, 1);
                #if UNITY_UV_STARTS_AT_TOP
                    o.pos.y = -o.pos.y;
                #endif
                return o;
            }

            PointVertexData pointVertex(uint id : SV_VertexID) { return PointQuad(id, false); }
            PointVertexData maskVertex(uint id : SV_VertexID) { return PointQuad(id, true); }

            float2 PointBlock(sampler2D field, sampler2D owners, float2 uv, float z,
                              float3 ignore, float rise, float2 neighbour)
            {
                float4 body = tex2Dlod(field, float4(uv, 0, 0));
                if (max(body.r, body.b) + rise <= z) return 0;
                float2 ids = tex2Dlod(owners, float4(uv, 0, 0)).rg;
                // Only ground-connected runs cast back onto their own light.
                // G < 0 encodes a second solid; leave ordinary foliage intact.
                if (_PointCore.w > 0)
                {
                    if (ids.x == _PointCore.w && body.a > _PointSupportLimit)
                        body.r = body.a = 0;
                    if (body.g < 0 && ids.y == _PointCore.w && -1 - body.g > _PointSupportLimit)
                        body.g = body.b = 0;
                }
                return Occlusion(body, z, _Field.w, ids, ignore, rise, field, uv, neighbour);
            }

            float2 PointVisibility(float2 start, float z, float3 delta, float3 ignore)
            {
                float reach = length(delta.xy);
                if (reach < _Field.w || _PointColor.a <= 0) return float2(1,0);
                int count = clamp((int)ceil(reach / _Field.w), 1, 64);
                float stride = reach / count;
                float rise = abs(delta.z) / count * .5;
                float2 neighbour = (abs(delta.x) > abs(delta.y) ? float2(1,0) : float2(0,1)) * _Field.xy * _Field.w;
                float solid = 0, leaves = 0, first = 1;
                [loop] for (int i = 0; i < count; i++)
                {
                    float t = (i + .5) / count;
                    float2 uv = start + delta.xy * (t * _Field.xy);
                    float sampleZ = z + delta.z * t + _Field.w;
                    float2 hit = PointBlock(_PointField, _Owners, uv, sampleZ, ignore, rise, neighbour);
                    if (_Moving > 0 && hit.x < 1)
                        hit = max(hit, PointBlock(_MovingHeight, _MovingOwner, uv, sampleZ, ignore, rise, neighbour));
                    if (hit.x + hit.y > 0) first = min(first, t);
                    solid = max(solid, hit.x);
                    leaves += hit.y;
                    if (solid >= 1) break;
                }
                float visibility = (1 - solid) * exp2(-leaves * stride / LeafHalfDistance);
                if (visibility >= 1) return float2(1,0);
                float travel = first * length(delta);
                float fade = saturate(travel / _PointShadow.y);
                float strength = lerp(_PointColor.a, _PointShadow.x, fade);
                // A blocker close to the emitter subtends a wider penumbra.
                float projected = _PointFilter.z * travel / max(_Field.w, length(delta) - travel);
                float spread = saturate(fade + projected / MaxRadius);
                float radius = MaxRadius * lerp(_PointShadow.z, _PointShadow.w, spread);
                return float2(lerp(1, visibility, strength), radius);
            }

            float4 pointMask(PointVertexData input) : SV_Target
            {
                float2 uv = _PointWindow.xy + input.uv * _PointWindow.zw;
                float4 receiver = tex2Dlod(_Receivers, float4(uv,0,0));
                if (IsWater(uv, receiver)) return float4(1,0,-65000,0);
                float2 foot = _RayBounds.xy + uv * _RayBounds.zw - float2(0, receiver.g);
                float3 delta = _PointLight.xyz - float3(foot, receiver.r);
                if (dot(delta,delta) >= _PointLight.w * _PointLight.w)
                    return float4(1,0,receiver.a,0);
                float2 start = _Viewport.xy + uv * _Viewport.zw - float2(0, receiver.g * _Field.y);
                float owner = tex2Dlod(_Normals, float4(uv,0,0)).a;
                float2 mask = PointVisibility(start, receiver.r, delta, ShadowOwners(receiver.a, owner));
                return float4(mask, receiver.a, mask.x < 1 ? 1 : 0);
            }

            float4 pointHorizontal(PointVertexData input) : SV_Target
            {
                return FilterPenumbra(_TRPointMask, input.uv, float2(_PointFilter.x,0), _PointShadow.w);
            }

            float4 ShadePoint(PointVertexData input, bool soft)
            {
                float2 uv = input.uv;
                float2 world = _RayBounds.xy + uv * _RayBounds.zw;
                float4 receiver = tex2Dlod(_Receivers, float4(uv,0,0));
                float2 foot = world - float2(0, receiver.g);
                float3 delta = _PointLight.xyz - float3(foot, receiver.r);
                float distance2 = dot(delta,delta);
                float range = saturate(1 - distance2 / (_PointLight.w * _PointLight.w));
                float2 screen = world - _PointRect.xy;
                float beam = 1;
                if (_PointCone.w > 0)
                {
                    float alignment = dot(screen, _PointCone.xy) * rsqrt(max(.000001, dot(screen, screen)));
                    if (alignment <= _PointCone.z) return 0;
                    beam = smoothstep(0, 1, (alignment - _PointCone.z) * _PointCone.w);
                }
                float d2 = dot(screen, screen) / max(.000001, _PointCore.x * _PointCore.x);
                bool fixture = _PointCore.w > 0 && receiver.a == _PointCore.w;
                float glow = _PointCore.x > 0 && (fixture || receiver.a == 0) ?
                    _PointCore.y * (exp2(-2.5 * d2) + .1 * exp2(-.65 * d2)) : 0;
                if ((range <= 0 && glow < .0001) || (receiver.a == 0 && MapCoverage(uv) < .5)) return 0;
                float4 surface = tex2Dlod(_Normals, float4(uv,0,0));
                bool sea = receiver.b < 0;
                float3 normal = receiver.a == 0 && !sea ? float3(0,0,1) : surface.xyz * 2 - 1;
                float facing = saturate(dot(normal, delta) * rsqrt(max(.000001, distance2)));
                float2 start = _Viewport.xy + uv * _Viewport.zw - float2(0, receiver.g * _Field.y);
                float2 shadow = float2(1,0);
                [branch] if (!IsWater(uv, receiver))
                {
                    float3 grass = GrassRoot(uv, world, receiver);
                    if (soft)
                    {
                        float2 local = (uv - _PointWindow.xy) / _PointWindow.zw;
                        float2 root = local + grass.xy / (_RayBounds.zw * _PointWindow.zw);
                        if (all(root >= 0) && all(root < 1)) local = root;
                        shadow = FilterPenumbra(_TRPointHorizontal, local, float2(0,_PointFilter.y), _PointShadow.w).rg;
                    }
                    else
                    {
                        float3 ray = delta - float3(grass.xy, 0);
                        shadow = PointVisibility(start + grass.xy * _Field.xy, receiver.r, ray,
                            ShadowOwners(receiver.a, surface.a));
                    }
                    shadow.x = lerp(shadow.x, 1, grass.z);
                }
                float visibility = shadow.x;
                if (_PointDebug > 0)
                    return float4(1 - visibility, 0, soft ? shadow.y / MaxRadius : 0, 0) * step(.00001, range);
                float falloff = range * range / (1 + 2 * (1 - range));
                float mist = LocalMist(foot);
                float along = (mist + 2 * LocalMist(foot + .5 * delta.xy) + LocalMist(_PointLight.xy)) * .25;
                float transmission = exp(-_FogExtinction * along * sqrt(distance2));
                float3 artwork = tex2Dlod(_TRPointSource, float4(uv,0,0)).rgb;
                float3 diffuse = artwork * facing * transmission;
                if (sea)
                {
                    float run = max(0, _FloodProfile.x - _PointLight.y);
                    float rise = run * (_FloodProfile.y + run * _FloodProfile.z);
                    beam *= (1 - _FloodProfile.w) * smoothstep(-.12, .08, _PointLight.z - rise);
                    float foam = saturate(-1 - receiver.b);
                    float3 halfDir = normalize(delta * rsqrt(max(.000001, distance2)) + float3(0,0,1.001));
                    float glint = pow(saturate(dot(normal, halfDir)), 32) * facing;
                    diffuse = lerp(.32 * diffuse + .16 * transmission * glint, diffuse, foam);
                }
                // Use the same optical path for the halo, without imprinting
                // high-frequency eddies on the receiver through its attenuation.
                float haze = mist, haloTransmission = transmission;
                [branch] if (_PointMistLod > 0)
                {
                    haze = LocalMist(foot, _PointMistLod);
                    float density = (haze + 2 * LocalMist(foot + .5 * delta.xy, _PointMistLod)
                        + LocalMist(_PointLight.xy, _PointMistLod)) * .25;
                    haloTransmission = exp(-_FogExtinction * density * sqrt(distance2));
                }
                float scatter = _PointCore.z * haze * (.35 + .65 * haloTransmission);
                float3 light = (diffuse + scatter) * (falloff * visibility) + glow * (1 - saturate(mist));
                return float4(_PointColor.rgb * light * beam, 0);
            }

            float4 pointPixel(PointVertexData input) : SV_Target { return ShadePoint(input, false); }
            float4 pointSoft(PointVertexData input) : SV_Target { return ShadePoint(input, true); }
        ENDCG
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma multi_compile_local_fragment _ TR_HEIGHT_SKIP

            sampler2D _ShadowMask, _AirMask;
            float2 _Fill;       // ambient floor, additional upward-facing fill
            float3 _ShadowTint;
            float4 _GlobalTint; // project-space color and independent strength
            sampler2D _LightRamp;
            float4 _CloudLight; // shade, scatter density, highlight tint, contrast
            float3 _CloudAir;
            float3 _AirColor;
            sampler2D _ShaftLight;
            float3 _RampParams; // highlight tint, protect dark detail, surface contrast

            float4 _AirSize; // half-resolution size and inverse size, zero for full resolution
            float AirFraction(float2 uv, float4 receiver, float2 baseUV)
            {
                if (_AirSize.x == 0) return tex2D(_AirMask, uv).r;
                // Reconstruct only across matching owner, elevation and depth.
                float2 p = uv * _AirSize.xy - .5;
                float2 f = frac(p);
                float2 origin = floor(p) + .5;
                float value = 0, weight = 0;
                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    float2 k = float2(i & 1, i >> 1);
                    float4 q = tex2Dlod(_AirMask, float4((origin + k) * _AirSize.zw, 0, 0));
                    float2 w = lerp(1 - f, f, k);
                    float2 gap = abs(q.gb - receiver.rg);
                    float a = q.a == receiver.a ? w.x * w.y * saturate(1 - max(gap.x, gap.y) / (4 * _Field.w)) : 0;
                    value += q.r * a;
                    weight += a;
                }
                // A one-pixel twig may not have a matching low-resolution tap.
                if (weight < .001)
                    return AirSample(baseUV, receiver.r, .5);
                return value / weight;
            }

            float Shadow(float2 uv, float2 start, float z, float3 ignored, float weather, float3 grass)
            {
                float visibility;
                if (_Control.w > 0)
                    visibility = tex2Dlod(_ShadowMask, float4(uv + grass.xy / _RayBounds.zw, 0, 0)).r;
                else
                {
                    float2 hit = Visibility(start + grass.xy * _Field.xy, z, 384, ignored);
                    visibility = ShadowVisibility(hit.x, ShadowProgress(hit.y, weather));
                }
                return lerp(visibility, 1, grass.z);
            }

            float4 frag(v2f_img input) : SV_Target
            {
                float2 uv = _Viewport.xy + _Viewport.zw * input.uv;
                float overcast = WeatherWeight(input.uv);
                float2 world = _RayBounds.xy + _RayBounds.zw * input.uv;
                float daylight = _RayCloud.z * (1 - overcast);
                if (_Control.z == 8) return float4(ZoneWeight(input.uv).xxx, 1);
                float4 field = tex2D(_MainTex, uv);
                if (_Control.z == 1)
                {
                    float height = max(field.r, field.b);
                    if (_Moving > 0)
                    {
                        float4 moving = tex2D(_MovingHeight, uv);
                        height = max(height, max(moving.r, moving.b));
                    }
                    height /= _Field.z;
                    return float4(height.xxx, 1);
                }

                // The isolated shadow view includes the footprint hidden
                // behind sprites, matching the HTML ground projection.
                float4 receiver = tex2D(_Receivers, input.uv);
                bool water = IsWater(input.uv, receiver);
                bool sea = receiver.b < 0;
                if (_Control.z == 7)
                {
                    float ground = water ? 1 : lerp(1, Shadow(input.uv, uv, 0, 0, overcast,
                        GrassRoot(input.uv, world, receiver)), _ShadowStrength.x);
                    if (daylight > 0) ground *= lerp(1, CloudTransmission(world, 0) * FogTransmission(world, 0), saturate(daylight));
                    return float4(ground.xxx, 1);
                }

                float2 baseUV = uv - float2(0, receiver.g * _Field.y);
                float z = receiver.r;
                float4 surface = tex2D(_Normals, input.uv);
                float3 N = surface.xyz * 2 - 1;
                if (_Control.z == 5) return float4(receiver.a != 0 || sea ? N * .5 + .5 : float3(0,0,0), 1);
                if (_Control.z == 6) return float4((z / _Field.z).xxx, 1);
                float air = 0;
                float density = lerp(_Control.y, _CloudLight.y, overcast);
                float3 airColor = lerp(_AirColor, _CloudAir, overcast);
                float transmission = 1;
                if (daylight > 0)
                {
                    float2 foot = world - float2(0, receiver.g);
                    // Diffuse sky fill keeps the ground from looking like a cloud texture.
                    float surfaceSun = lerp(1, CloudTransmission(foot, z), .32) * FogTransmission(foot, z);
                    transmission = lerp(1, surfaceSun, saturate(daylight));
                }
                if (density > 0 && (_Control.z == 0 || _Control.z == 3))
                {
                    float path = AirFraction(input.uv, receiver, baseUV) * saturate(1 - z / _Field.z);
                    // Base haze has no copy of the ground-plane cloud silhouette.
                    air = path * density * (1 - saturate(daylight) * _RayCloud.x);
                }
                float shaft = 0;
                if (_RayCloud.w > 0)
                    shaft = daylight * _RayCloud.w * tex2Dlod(_ShaftLight, float4(input.uv, 0, 0)).r;
                if (_Control.z == 3) return float4(airColor * (air + shaft), 1);

                float visibility = transmission;
                [branch] if (!water)
                    visibility *= Shadow(input.uv, baseUV, z, ShadowOwners(receiver.a, surface.a), overcast,
                        GrassRoot(input.uv, world, receiver));
                float facing = 1;
                float3 L = normalize(float3(_Sun.xy, _Sun.z));
                // Ground has no stored normal. Preserve its direct visibility
                // and use an upward normal for the sky term only.
                if (receiver.a != 0 || sea)
                {
                    N = normalize(N);
                    facing = saturate(dot(L, N));
                }
                else N = float3(0, 0, 1);
                float lit = visibility * facing;
                if (_Control.z == 2) return float4(lit.xxx, 1);

                // Premultiplied Scene view overlay. The original scene color
                // and all renderer materials are untouched.
                float2 localFill = lerp(_Fill, _CloudFill.xy, overcast);
                float fill = saturate(localFill.x + localFill.y * saturate(N.z));
                // Keep soft shadow visibility independent of the stepped surface ramp.
                float u = (floor(facing * 255 + .5) + .5) / 256;
                float4 ramp = tex2Dlod(_LightRamp, float4(u, .5, 0, 0));
                float shade = lerp(_Control.x, _CloudLight.x, overcast) * (1 - fill);
                float tint = lerp((1 - ramp.a) * shade, 1, ramp.a * lerp(_RampParams.x, _CloudLight.z, overcast));
                float ink = _RampParams.y > 0 && receiver.a != 0 ? saturate(.12 + 3.2 * receiver.b) : 1;
                float foam = saturate(-1 - receiver.b);
                if (sea) ink = lerp(.32, 1, foam);
                float opacity = lerp(shade, tint, visibility) * ink;
                float3 pigment = lerp(_ShadowTint * shade, ramp.rgb * tint, visibility) * ink;

                // Change the amplitude even on the flat ends of the two-tone ramp.
                // Ground has no receiver and its synthetic facing of 1 must not boost it.
                float response = receiver.a != 0 || sea ? (2 * facing - 1) * lerp(_RampParams.z, _CloudLight.w, overcast) : 0;
                float darken = max(0, -response);
                // Retain ambient light on both the artwork and the shadow tint.
                opacity += max(0, 1 - fill - opacity) * darken;
                pigment *= 1 - (1 - fill) * darken;
                // Weight highlights by source luminance so ink lines stay dark.
                float lift = max(0, response) * visibility * .32 * (sea ? foam : saturate(3.2 * receiver.b));
                if (sea)
                {
                    float glint = pow(saturate(dot(N, normalize(L + float3(0,0,1)))), 40);
                    lift += .2 * shade * visibility * glint * (1 - foam);
                }
                opacity = lerp(opacity, 1, lift);
                pigment = lerp(pigment, 1, lift);

                // A dark tile can be darker than the shadow tint itself.
                // Retain continuous diffuse modulation even when both slopes
                // land on the same step of the two-colour ramp.
                if (surface.a > .5)
                {
                    float attenuation = shade * (1 - lit);
                    pigment *= 1 - attenuation;
                    opacity = lerp(opacity, 1, attenuation);
                }

                // Tint the whole composite uniformly, then add untinted air scattering.
                pigment = lerp(pigment, _GlobalTint.rgb, _GlobalTint.a);
                opacity = lerp(opacity, 1, _GlobalTint.a);
                pigment *= lerp(_AmbientGain, _CloudGain, overcast);
                float haze = saturate(air * .38);
                float coverage = lerp(opacity, 1, haze);
                float3 rgb = lerp(pigment, airColor, haze);
                // Add shaft radiance separately so it is not reduced by haze opacity.
                return float4(rgb + airColor * (1 - exp(-shaft)), coverage);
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
            #pragma multi_compile_local_fragment _ TR_HEIGHT_SKIP

            float4 shadowMask(v2f_img input) : SV_Target
            {
                float4 receiver = tex2D(_Receivers, input.uv);
                // Give water a separate filter group so it cannot brighten adjacent land.
                if (IsWater(input.uv, receiver)) return float4(1,0,-65000,0);
                if (_Control.z == 7) receiver = 0;
                float2 start = _Viewport.xy + _Viewport.zw * input.uv - float2(0, receiver.g * _Field.y);
                float surface = receiver.a == 0 ? 0 : tex2Dlod(_Normals, float4(input.uv, 0, 0)).a;
                float2 hit = Visibility(start, receiver.r, 384, ShadowOwners(receiver.a, surface));
                float weather = WeatherWeight(input.uv);
                float contact = lerp(_Penumbra.x, _Penumbra.y, weather);
                float farSoftness = lerp(_CloudFill.z, _CloudFill.w, weather);
                float t = ShadowProgress(hit.y, weather);
                float radius = MaxRadius * lerp(contact, farSoftness, t);
                return float4(ShadowVisibility(hit.x, t), hit.x < 1 ? radius : 0, receiver.a, hit.x < 1 ? 1 : 0);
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

            float4 filterShadow(v2f_img input) : SV_Target
            {
                return FilterPenumbra(_MainTex, input.uv, _BlurAxis, _Control.w);
            }
            ENDCG
        }
        Pass
        {
            Name "AirSamples"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment sampleAir
            #pragma multi_compile_local_fragment _ TR_AIR_SKIP

            // A 4x4 Bayer permutation gives 16 distinct offsets per stratum.
            // The phase is deterministic so a still Scene view never flickers.
            float AirPhase(uint2 pixel)
            {
                uint x = pixel.x ^ pixel.y;
                uint y = pixel.y;
                uint rank = ((x & 1u) << 3) | ((y & 1u) << 2) | (x & 2u) | ((y & 2u) >> 1);
                return (rank + .5) / 16.0;
            }

            float4 sampleAir(v2f_img input) : SV_Target
            {
                float4 receiver = tex2D(_Receivers, input.uv);
                float2 baseUV = _Viewport.xy + _Viewport.zw * input.uv - float2(0, receiver.g * _Field.y);
                float phase = AirPhase((uint2)input.pos.xy);
                float sunlit = 0;
                #if defined(TR_AIR_SKIP)
                [loop]
                #else
                [unroll]
                #endif
                for (int n = 0; n < 4; ++n)
                {
                    sunlit += .25 * AirSample(baseUV, receiver.r, (n + phase) * .25);
                }
                // Filter only the fraction. Apply the actual path length
                // and fog strength at the receiving pixel in the composite.
                return float4(sunlit, receiver.r, receiver.g, receiver.a);
            }
            ENDCG
        }
        Pass
        {
            Name "ReconstructAir"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment filterAir

            float4 filterAir(v2f_img input) : SV_Target
            {
                float4 center = tex2D(_MainTex, input.uv);
                float sum = 4 * center.r, total = 4;
                // [1 2 3 4 3 2 1] weights all four phase residues equally
                // on flat ground. Respect silhouettes and height/depth jumps.
                [unroll]
                for (int k = -3; k <= 3; k++)
                {
                    if (k == 0) continue;
                    float4 q = tex2Dlod(_MainTex, float4(input.uv + k * _BlurAxis, 0, 0));
                    if (q.a != center.a) continue;
                    float2 gap = abs(q.gb - center.gb);
                    float w = (4 - abs(k)) * saturate(1 - max(gap.x, gap.y) / (4 * _Field.w));
                    sum += w * q.r;
                    total += w;
                }
                return float4(sum / total, center.gba);
            }
            ENDCG
        }
        Pass
        {
            Name "Receivers"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex surfaceVertex
            #pragma fragment surfacePixel

            sampler2D _LocalData, _LocalNormal;
            float4 _Visible, _WorldRect;
            float4 _Scale; // world units per row, signed aspect, gain, owner
            float _RootY, _Lift, _BuildingDetail;

            float4 surfaceVertex(uint id : SV_VertexID) : SV_POSITION
            {
                uint index = id < 3 ? id : 5 - id + 1;
                float2 corner = float2(index & 1, index >> 1);
                float2 world = _WorldRect.xy + corner * _WorldRect.zw;
                float2 clipPos = (world - _Visible.xy) / _Visible.zw * 2 - 1;
                #if UNITY_UV_STARTS_AT_TOP
                    clipPos.y = -clipPos.y;
                #endif
                return float4(clipPos, 0, 1);
            }

            float2 _PixelStep;
            void surfacePixel(float4 pos : SV_POSITION, out float4 receiver : SV_Target0,
                              out float4 normal : SV_Target1)
            {
                float2 world = _Visible.xy + pos.xy * _PixelStep;
                float2 uv = (world - _WorldRect.xy) / _WorldRect.zw;
                uv.y = 1 - uv.y;
                if (_Scale.y < 0) uv.x = 1 - uv.x;
                float4 data = tex2Dlod(_LocalData, float4(uv, 0, 0));
                clip(abs(data.a) - .5);
                float4 local = tex2Dlod(_LocalNormal, float4(uv, 0, 0));
                float3 n = local.xyz;
                // Sprite up projects from north + height. Project the relief
                // gradient onto this face before instance scaling and mirroring.
                float3 slope = float3(abs(data.a) - 1, local.a, local.a) * _BuildingDetail;
                n += slope - n * dot(n, slope);
                n *= float3(_Scale.y, 1, rcp(_Scale.z));
                // Unpack the class before passing luminance to the ramp.
                float surface = floor(data.z * .5);
                data.z -= surface * 2;
                normal = float4(normalize(n) * .5 + .5, surface / 3);
                receiver = float4(data.x * _Scale.x * _Scale.z + _Lift,
                    world.y - _RootY + data.y * _Scale.x, data.z, data.a < 0 ? -_Scale.w : _Scale.w);
            }
            ENDCG
        }
        // Multiply the original scene before drawing the straight-alpha overlay.
        Pass
        {
            Name "AmbientMultiply"
            Blend Zero SrcColor
            ColorMask RGB
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment ambientMultiply
            #pragma target 3.5
            float4 ambientMultiply(v2f_img input) : SV_Target
            {
                if (MapCoverage(input.uv) < .5) return 1;
                return float4(lerp(_AmbientGain, _CloudGain, WeatherWeight(input.uv)) * _DayExposure, 1);
            }
            ENDCG
        }
        Pass
        {
            Name "Composite"
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment composite
            #pragma target 3.5
            float4 composite(v2f_img input) : SV_Target
            {
                float4 light = tex2D(_MainTex, input.uv) * MapCoverage(input.uv);
                light.rgb *= _DayExposure;
                return light;
            }
            ENDCG
        }
        // Blend low priorities first. One draw per visible zone on cache rebuild.
        Pass
        {
            Name "WeatherWeight"
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask R
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment weatherZone
            float4 _WeatherBounds, _WeatherRect;
            #pragma target 3.5
            float4 _WeatherEdge; // fade width, weather, corner radius, irregularity

            float edgeHash(float2 p)
            {
                float3 h = frac(p.xyx * float3(.1031, .1030, .0973));
                h += dot(h, h.yzx + 33.33);
                return frac((h.x + h.y) * h.z) * 2 - 1;
            }

            float edgeNoise(float2 p)
            {
                float2 cell = floor(p);
                float2 f = smoothstep(0, 1, frac(p));
                return lerp(lerp(edgeHash(cell), edgeHash(cell + float2(1, 0)), f.x),
                            lerp(edgeHash(cell + float2(0, 1)), edgeHash(cell + 1), f.x), f.y);
            }

            float zoneDepth(float2 world)
            {
                float2 q = abs(world - _WeatherRect.xy) - _WeatherRect.zw + _WeatherEdge.z;
                return _WeatherEdge.z - length(max(q, 0)) - min(max(q.x, q.y), 0);
            }

            // Cloud lobes on a jittered world grid. Positive distance is inside.
            float cloudDepth(float2 world, float depth, float span)
            {
                float cellSize = span * .245;
                float2 grid = floor(world / cellSize);
                float field = depth - .285 * span;
                float blend = .055 * span;
                [unroll] for (int y = -1; y <= 1; ++y)
                [unroll] for (int x = -1; x <= 1; ++x)
                {
                    float2 id = grid + float2(x, y);
                    float2 jitter = float2(edgeHash(id + 5.8), edgeHash(id + 23.1));
                    float2 center = (id + .5 + .275 * jitter) * cellSize;
                    float inset = zoneDepth(center);
                    float radius = span * (.16 + .058 * edgeHash(id + 71.3));
                    // Suppress detached lobes and leave room for a soft outer edge.
                    if (inset < .20 * span) continue;
                    radius = min(radius, inset - .04 * span);
                    float lobe = radius - length(world - center);
                    float h = saturate(1 - abs(lobe - field) / blend);
                    field = max(field, lobe) + .25 * blend * h * h;
                }
                return field;
            }

            float4 weatherZone(v2f_img input) : SV_Target
            {
                float2 world = _WeatherBounds.xy + _WeatherBounds.zw * input.uv;
                float d = zoneDepth(world);
                float fade = _WeatherEdge.x;
                float strength = _WeatherEdge.w;
                float cloud = smoothstep(.35, 1, strength);
                float span = 2 * min(_WeatherRect.z, _WeatherRect.w);
                float soft = min(.14 * span, fade * .46);
                float band = lerp(fade, .32 * span + .5 * soft, cloud);
                float weight = step(band, d);
                if (strength == 0 && fade > 0) weight = smoothstep(0, fade, d);
                [branch] if (d > 0 && d < band && strength > 0)
                {
                    float2 p = world * .25;
                    float n = .7 * edgeNoise(p) + .3 * edgeNoise(p * 2.13 + 17.7);
                    float t = saturate(d / max(.00001, fade));
                    float field = d - .5 * fade + fade * strength * n * t * (1 - t);
                    [branch] if (cloud > 0)
                    {
                        float detail = edgeNoise(world * (11 / span) + 4.3);
                        float lobes = cloudDepth(world, d, span) + (.023 * n + .012 * detail) * span;
                        field = lerp(field, lobes, cloud);
                    }
                    float width = lerp(fade, soft, cloud);
                    weight = width > 0 ? smoothstep(-.5 * width, .5 * width, field) : step(0, field);
                    if (cloud > 0 && width > 0) weight = min(weight, smoothstep(0, .32 * width, d));
                }
                return float4(_WeatherEdge.y, 0, 0, weight);
            }
            ENDCG
        }
        Pass
        {
            Name "CloudShafts"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment cloudShafts
            sampler2D _Openings;
            float4 _OpeningBounds;
            float OpeningAt(float2 uv, float weight)
            {
                float2 profile = tex2Dlod(_Openings, float4(uv, 0, 0)).rg;
                return lerp(profile.x, profile.y, weight);
            }

            // A wide clearing gets soft skylight. Narrow gaps get a directional
            // highlight only where the sky is more open than on either side.
            float BeamOpening(float2 uv, float2 side, float weight)
            {
                float center = OpeningAt(uv, weight);
                float adjacent = .5 * (OpeningAt(uv - side, weight) + OpeningAt(uv + side, weight));
                float focused = .18 * center + 2.4 * max(0, center - adjacent);
                // Fade the narrow highlight into a dim, broad 1:2:1 filter.
                // Reuse the side samples so the softened foot costs no extra taps.
                float diffuse = .09 * (center + adjacent);
                return lerp(focused, diffuse, lerp(_RaySoftness, _ShaftFootSoftness, weight));
            }

            float4 cloudShafts(v2f_img input) : SV_Target
            {
                float2 uv = input.uv;
                if (_Control.z == 0 && MapCoverage(uv) < .5) return 0;
                float2 receiver = tex2D(_Receivers, uv).rg;
                float span = _LayerHeights.x - receiver.x;
                if (span <= 0) return 0;
                float2 world = _RayBounds.xy + uv * _RayBounds.zw;
                float2 fieldUV = _Viewport.xy + uv * _Viewport.zw;
                float dz = span / ShaftLayers;
                float2 axis = _CloudProjection.zw + float2(0, 1);
                float2 side = float2(axis.y, -axis.x) / max(length(axis), .001);
                side *= _CloudScale.y / _OpeningBounds.zw;
                // Resolve narrow gaps between the eight more expensive geometry taps.
                float2 quarter = ShaftStep(span, _OpeningBounds.zw);
                float light = 0, transmittance = 1;
                [loop]
                for (int i = 0; i < ShaftLayers; i++)
                {
                    float h = _LayerHeights.x - (i + .5) * dz;
                    float dy = receiver.y + h - receiver.x;
                    float2 p = world - float2(0, dy);
                    float mist = h < _LayerHeights.y ? LocalMist(p) : 0;
                    float clear = _RayClear / _LayerHeights.x;
                    float extinction = clear + mist * _FogExtinction;
                    float stepT = exp(-extinction * dz);
                    float effectiveLength = extinction < .0001 ? dz : (1 - stepT) / extinction;
                    float scatter = clear + mist * _RayFogGain / _LayerHeights.y;
                    float2 center = (p - _CloudProjection.zw * h - _OpeningBounds.xy) / _OpeningBounds.zw;
                    float weight = GroundWeight(h);
                    float aperture = .25 * (BeamOpening(center - 1.5 * quarter, side, weight)
                                          + BeamOpening(center - .5 * quarter, side, weight)
                                          + BeamOpening(center + .5 * quarter, side, weight)
                                          + BeamOpening(center + 1.5 * quarter, side, weight));
                    float incoming = aperture * FogTransmission(p, h);
                    if (scatter * incoming > 0)
                    {
                        float visible = AirVisibility(fieldUV - float2(0, dy * _Field.y), h, 32);
                        light += transmittance * scatter * effectiveLength * incoming * visible;
                    }
                    transmittance *= stepT;
                }
                return float4(light, 0, 0, 1);
            }
            ENDCG
        }
        Pass
        {
            Name "CloudFlow"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment cloudFlow
            float4 _FlowDisplay; // buffer size, layer selection, signed wind speed

            float3 WindArrow(float3 background, float2 pixel, float2 wind, float3 tint)
            {
                float2 p = (frac(pixel / 112) - .5) * 112;
                float2 axis = normalize(wind) * sign(_FlowDisplay.w);
                float halfLength = 5 + 10 * sqrt(length(wind) * abs(_FlowDisplay.w));
                float x = dot(p, axis);
                float y = abs(dot(p, float2(-axis.y, axis.x)));
                float shaft = max(abs(x) - halfLength, y);
                float head = max(abs(y - (halfLength - x) * .75), abs(halfLength - x - 3) - 3);
                float d = min(shaft, head);
                float3 rim = lerp(background, float3(.015, .03, .045), 1 - smoothstep(1.7, 2.7, d));
                return lerp(rim, tint, 1 - smoothstep(.65, 1.5, d));
            }

            float4 cloudFlow(v2f_img input) : SV_Target
            {
                float2 world = _RayBounds.xy + input.uv * _RayBounds.zw;
                float2 depth = CloudDepths(CloudDensities(world, world), _RaySoftness);
                if (_FlowDisplay.z == 1) depth.y = 0;
                if (_FlowDisplay.z == 2) depth.x = 0;
                float3 high = float3(.08, .72, .95);
                float3 low = float3(1, .51, .12);
                float3 color = lerp(float3(.025, .045, .075), high, depth.x);
                color = lerp(color, lerp(low, 1, depth.x), depth.y);
                if (_FlowDisplay.w != 0)
                {
                    float2 pixel = input.uv * _FlowDisplay.xy;
                    if (_FlowDisplay.z != 2) color = WindArrow(color, pixel, HighWind, high);
                    if (_FlowDisplay.z != 1) color = WindArrow(color, pixel + 56, LowWind, low);
                }
                return float4(color, 1);
            }
            ENDCG
        }
        Pass
        {
            Name "MapSilhouette"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment mapSilhouette
            sampler2D _MaskSprite;
            float _MaskWater, _MaskGrass;
            float4 mapSilhouette(v2f_img input) : SV_Target
            {
                float4 tile = tex2D(_MaskSprite, input.uv);
                clip(tile.a - .05);
                float wet = _MaskWater < 0 ? 0 : lerp(1, smoothstep(.025,.15,tile.b-tile.r), _MaskWater);
                return float4(1, wet > .5 ? 1 : .25 * _MaskGrass, 0, 1);
            }
            ENDCG
        }
        Pass
        {
            Name "ProjectedOpenings"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment projectedOpenings
            float4 _OpeningBounds;
            float4 projectedOpenings(v2f_img input) : SV_Target
            {
                float2 world = _OpeningBounds.xy + input.uv * _OpeningBounds.zw;
                if (_RayCloud.x <= 0) return 1;
                if (_RayCloud.x >= 1) return 0;
                float2 lower = world + _CloudProjection.zw * _LayerHeights.x;
                float2 density = CloudDensities(lower + _CloudProjection.xy * 4, lower);
                float2 cloud = CloudDepths(density, _RaySoftness);
                float2 ground = CloudDepths(density, _ShaftFootSoftness);
                return float4(exp(-3.6 * float2(cloud.x + cloud.y, ground.x + ground.y)), 0, 1);
            }
            ENDCG
        }
        Pass
        {
            Name "ReduceHeight"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment reduceHeight
            float4 _MainTex_TexelSize;
            float _ReduceCasters;
            float reduceHeight(v2f_img input) : SV_Target
            {
                float top = 0;
                [unroll] for (int i = 0; i < 16; ++i)
                {
                    float2 uv = input.uv + (float2(i % 4, i / 4) - 1.5) * abs(_MainTex_TexelSize.xy);
                    float4 cell = tex2Dlod(_MainTex, float4(uv, 0, 0));
                    if (_ReduceCasters > 0 && _Moving > 0)
                        cell = max(cell, tex2Dlod(_MovingHeight, float4(uv, 0, 0)));
                    top = max(top, max(cell.r, cell.b));
                }
                return top;
            }
            ENDCG
        }
        Pass
        {
            Name "PrefilterOpenings"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment prefilterOpenings
            float4 _OpeningBounds;
            float4 prefilterOpenings(v2f_img input) : SV_Target
            {
                // Cover a full ground-level sample interval along the ray only.
                // The same map serves elevated receivers with shorter intervals.
                float2 stepUV = ShaftStep(_LayerHeights.x, _OpeningBounds.zw);
                float2 sum = 0;
                [unroll] for (int i = 0; i < 8; ++i)
                {
                    float2 uv = input.uv + ((i + .5) / 8 - .5) * stepUV;
                    sum += tex2Dlod(_MainTex, float4(uv, 0, 0)).rg;
                }
                return float4(sum / 8, 0, 1);
            }
            ENDCG
        }
        // Draw projected point-light bounds after the ambient and directional passes.
        Pass
        {
            Name "HeightPointLight"
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex pointVertex
            #pragma fragment pointPixel
            ENDCG
        }
        Pass
        {
            Name "pointMask"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex maskVertex
            #pragma fragment pointMask
            ENDCG
        }
        Pass
        {
            Name "pointHorizontal"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex maskVertex
            #pragma fragment pointHorizontal
            ENDCG
        }
        Pass
        {
            Name "pointSoft"
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex pointVertex
            #pragma fragment pointSoft
            ENDCG
        }
        Pass
        {
            Name "SceneColorVolume"
            ColorMask RGB
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment gradeScene
            #pragma target 3.5
            #include "SceneColorVolume.cginc"
            sampler2D _GradeOverlay;

            float4 gradeScene(v2f_img input) : SV_Target
            {
                float3 rgb = tex2D(_MainTex, input.uv).rgb;
                float coverage = MapCoverage(input.uv);
                if (coverage < .5) return float4(rgb,1);
                float3 gain = lerp(_AmbientGain, _CloudGain, WeatherWeight(input.uv));
                float3 ground = SceneGrade(rgb, gain, _AmbientGain);
                // Same premultiplied overlay as Composite, without another full-screen draw.
                float4 light = tex2D(_GradeOverlay, input.uv) * coverage;
                return float4((ground * (1 - light.a) + light.rgb) * _DayExposure,1);
            }
            ENDCG
        }
    }
    Fallback Off
}

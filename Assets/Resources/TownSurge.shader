Shader "TidalResonance/Town Surge"
{
    Properties
    {
        [HideInInspector] _MainTex ("Lit town", 2D) = "black" {}
        _ReflectionStrength ("Reflection strength", Range(0,1)) = .38
        [HideInInspector] _WaterProfile ("Depth coefficients", Vector) = (0,0,0,0)
        _BreakerScale ("Main breaker width", Range(1,3)) = 2
        [HideInInspector] _FoamSpread ("Breaker spread", Range(0,1)) = 1
        _Surge ("Front, seconds, relative travel, cover", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent+50" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #include "UnityCG.cginc"
        float4 _Visible, _Surge;
        sampler2D _SurgePaint;
        v2f_img Fullscreen(uint id : SV_VertexID)
        {
            v2f_img o = (v2f_img)0;
            o.uv = float2((id << 1) & 2, id & 2);
            o.pos = float4(o.uv * 2 - 1,0,1);
            #if UNITY_UV_STARTS_AT_TOP
                o.pos.y = -o.pos.y;
            #endif
            return o;
        }
        ENDCG
        Pass
        {
            Name "SurgeSurface"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex Fullscreen
            #pragma fragment Surface
            float4 _WaterProfile;
            sampler2D _WeatherMap, _Receivers, _DryNormals;
            float _BreakerScale, _FoamSpread, _WeatherDifference, _HeightScale;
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
            // X drives deflection and impact. Y also includes foam left by a submerged edge.
            float2 Barrier(float2 uv, float level, float centerHeight, float persistence)
            {
                uv = saturate(uv);
                float2 surface = tex2Dlod(_Receivers, float4(uv,0,0)).rg;
                if (surface.r <= 0) return 0;
                float lift = SurfaceLift(uv, surface, level);
                float delay = Clearance(surface, lift);
                float waterHeight = WaterHeight(max(0, level + surface.g));
                float contact = 1-smoothstep(.08,.32,surface.g - waterHeight - lift);
                float barrier = smoothstep(-.025,.14,delay - level);
                // Only the water side of a height step retains foam. A submerged
                // roof must not turn white across its entire flat interior.
                float stepUp = (surface.r - centerHeight) / max(.01, _HeightScale);
                float duration = lerp(persistence,1.12,smoothstep(.15,.55,surface.r / max(.01,_HeightScale)));
                float remnant = smoothstep(.005,.065,stepUp) * (1-smoothstep(0,duration,level-delay));
                return contact * smoothstep(.015,.13,delay) * float2(barrier, max(barrier,remnant));
            }

            // Spread a step in the projected wall over nearby columns. At an
            // open corner only the existing wave may lap up the end of the wall.
            float2 WallStep(float4 side, float4 center, float level, float rise)
            {
                // Follow the higher breaking wave around the corner at first contact.
                if (side.a == 0) return float2(lerp(.36,.22,smoothstep(.15,.8,level))*rise,0);
                if (abs(side.a) != abs(center.a)) return 0;
                // A lower foot also sees deeper water. Only bridge the remaining drop.
                float slope = _WaterProfile.x + _WaterProfile.y * (2*level + center.g + side.g);
                float delta = clamp((center.g-side.g)*saturate(1-slope),-.43,.43);
                return max(0,float2(delta,-delta));
            }

            // Anchor the sheet at the projected foot, so its top does not flicker
            // independently on successive rows of the same column.
            // X is the dense rim, Y the thinning film on the wetted surface.
            float2 SurfaceFoam(float2 uv, float4 surface, float x, float level, float lift, float crestDistance)
            {
                [branch] if (surface.r <= 0 || surface.a == 0) return 0;
                // At first impact follow the continuous swell across a wall. Individual
                // spray pixels should not cut notches through the rolling cap.
                float front = max(level, min(.10,crestDistance + min(.10,surface.g)));
                if (front <= 0) return 0;
                lift += FrontLift(front) - FrontLift(level);
                level = front;
                float scale = max(.01,_HeightScale);
                float height = surface.r / scale;
                float water = WaterHeight(max(0,level + surface.g)) + lift;
                float gap = height - water;
                [branch] if (gap > .54 || gap < -1.15 || abs(surface.g-height) > .18) return 0;
                float4 above = tex2Dlod(_Receivers,float4(uv + float2(0,.20/_Visible.w),0,0));
                float rise = abs(above.a) == abs(surface.a) ? smoothstep(.05,.14,(above.r-surface.r)/scale) : 0;
                // A roof can be almost level or end just above the water. On these
                // faces the depth profile, not the wall slope, moves the contact line.
                // Keep the old slope test near the ground so a submerged fence
                // does not acquire a second horizontal stripe.
                float projected = smoothstep(.18,.48,height);
                float slope = _WaterProfile.x + 2*_WaterProfile.y * (level + surface.g);
                float behind = -gap / lerp(clamp(slope,.45,1),1,rise);
                float trail = projected * saturate((1.15-behind) / (1.15-.17));
                [branch] if (gap < -.54) return float2(0,trail);

                float2 dx = float2(1/_Visible.z,0);
                float2 bend = 0;
                [unroll] for (int k = 0; k < 6; k++)
                {
                    float2 offset = (.04+.058*k)*dx;
                    float4 left = tex2Dlod(_Receivers,float4(saturate(uv-offset),0,0));
                    float4 right = tex2Dlod(_Receivers,float4(saturate(uv+offset),0,0));
                    if (k == 0 && abs(left.a) != abs(surface.a) && abs(right.a) != abs(surface.a)) return 0;
                    // Six weights from 15/75 down to 10/75 sum to one.
                    bend += ((15-k)/75.0) * max(WallStep(left,surface,level,rise), WallStep(right,surface,level,rise));
                }
                float foot = _Visible.y + uv.y * _Visible.w - surface.g;
                float wash = Noise(float2(3.05*x,foot*1.6-_Surge.y*1.55));
                float crest = .11 * smoothstep(.35,.86,wash) * (1-.60*smoothstep(1.2,2.5,level));
                float top = (crest*max(rise,projected) + bend.x) * smoothstep(0,.09,level);
                float support = max(max(rise,projected),smoothstep(.06,.18,max(bend.x,bend.y)));
                float width = .12 + .09*wash + .77*bend.y;
                // Keep the last wet row opaque even at the trough of the cap.
                float rim = support * (1-smoothstep(.72*width,width,behind)) * (1-smoothstep(top,top+.006,gap));
                return float2(rim,trail);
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

            float3 Froth(float light)
            {
                // Stepped shadow, body and highlights keep the pixel-scale relief.
                float shade = .46*step(.37,light) + .32*step(.54,light) + .22*step(.68,light);
                return lerp(float3(.32,.44,.50),float3(.496,.605,.627),shade);
            }

            // The lighting renderer keeps the dry receiver maps for wetting tests.
            // Only the frame's visible surfaces are replaced by water.
            struct Layers
            {
                float4 paint : SV_Target0;
                float4 receiver : SV_Target1;
                float4 normal : SV_Target2;
            };

            Layers Dry(float2 uv)
            {
                Layers o;
                o.paint = 0;
                o.receiver = tex2Dlod(_Receivers,float4(uv,0,0));
                o.normal = tex2Dlod(_DryNormals,float4(uv,0,0));
                return o;
            }

            Layers Wet(float3 rgb, float foam, float2 slope, float height, float offset)
            {
                Layers o;
                o.paint = float4(rgb,1);
                // Negative B identifies water and carries foam coverage. Zero owner
                // prevents the submerged sprite from being treated as a light fixture.
                o.receiver = float4(max(0,height)*_HeightScale,offset,-1-foam,0);
                o.normal = float4(normalize(float3(slope,1))*.5+.5,0);
                return o;
            }

            Layers Surface(v2f_img i)
            {
                float2 p = floor((_Visible.xy + i.uv * _Visible.zw) * 50) * .02;
                float x = p.x;
                float distanceBehind = _Surge.x - p.y;
                float d = Crest(x) - p.y;
                float cover = _Surge.w;
                if (d < -.54 && cover == 0) return Dry(i.uv);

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
                float2 face = SurfaceFoam(i.uv,receiver,x,level,lift,d) * (1-cover);
                // Use the same foot and rise as the contact line, then release
                // the projection once the wall is under water.
                float attached = 1-smoothstep(0,1.15,depth);
                float offset = receiver.g * attached;
                float height = WaterHeight(max(0,level+offset)) + lerp(FrontLift(level),lift,attached);
                if (depth <= 0)
                {
                    if (face.x > .5 || (delay == 0 && spray+chop*.36+edge*1.1 > .95))
                        return Wet(Froth(foam),1,float2(chop,spray)-.5,height,offset);
                    return Dry(i.uv);
                }

                // Deflect nearby ripples away from the obstacle, leaving the main swell continuous.
                // Local water rise measures the advance since this part of town was hit.
                float spread = smoothstep(.42,2.2,level);
                float contact = 0, core = 0, contactFilm = 0;
                if (cover < 1)
                {
                    float reach = .15 + .14*chop + .05*drift + spread*(.32+.28*drift);
                    // A submerged edge breaks into patches instead of outlining both
                    // sides of a low fence for the same length of time.
                    float patch = smoothstep(.35,.73,.55*drift + .45*chop);
                    float persistence = lerp(.14,1.12,patch);
                    // A spiral avoids projecting four copies of a narrow post. Rotate
                    // smoothly with the current so adjacent pixels share similar probes.
                    float2 axis;
                    sincos(4*drift + 1.35*chop, axis.y, axis.x);
                    float2 push = 0;
                    [unroll] for (int n = 0; n < 12; n++)
                    {
                        float t = (n+.5)/12;
                        // Extend only the outer probes so the core stays connected.
                        float radius = reach * (.12+.88*t) + .23*spread*t*t*t;
                        float2 delta = axis * radius;
                        float2 hit = Barrier(i.uv + delta/_Visible.zw, level - delta.y, receiver.r, persistence);
                        contactFilm = max(contactFilm,hit.y * saturate((1.15-radius) / (1.15-.22)));
                        hit *= 1-.46*t*t;
                        contact = max(contact, hit.x);
                        // Keep an opaque rim at the waterline as the outer lace expands.
                        core = max(core, hit.y * (1-smoothstep(.15,.32,radius)));
                        push -= axis * hit.x;
                        // Golden angle between consecutive samples.
                        axis = mul(float2x2(-.737369,-.675490,.675490,-.737369),axis);
                    }
                    float impact = smoothstep(0,.03,depth) * (1-cover);
                    contact *= impact;
                    contactFilm = max(contactFilm * impact, face.y);
                    core = max(core * impact, face.x);
                    flow += push * (.036*impact);
                }

                // Break up the reflected sky into broad facets and short horizontal glints.
                float streak = Noise(flow * float2(2,11) + .32*drift);
                float ripple = Noise(flow * float2(6,32) + .48*drift);
                float2 slope = (float2(streak,ripple)-.5)*float2(.75,1.05);
                slope.y += .26 * (1-smoothstep(0,.45,edge));
                float facets = floor(saturate(drift*.52 + streak*.35 + ripple*.2)*6)/6;
                float facing = streak*.7 + ripple*.3;
                float overcast = tex2Dlod(_WeatherMap, float4(i.uv,0,0)).r * _WeatherDifference;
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

                // Scale only the main breaker's footprint behind the crest.
                // Wetting, contact foam and pore spacing use unscaled world distances.
                float foamEdge = edge / _BreakerScale;
                float width = .07 + .28*drift + .17*chop;
                float lip = 1-smoothstep(width*.42, width*1.6, foamEdge);
                float bubbles = smoothstep(.48,.76,.65*spray+.35*chop);
                float remnants = bubbles * (1-smoothstep(.12,1.24,foamEdge));
                float breaker = max(lip,remnants) * (1-cover);
                // The crest and the rim replenish the same film that drains in their wake.
                float fresh = max(breaker, max(core, contact * (1-.86*spread)));
                float extent = lerp(.5,1.62+.66*drift,_FoamSpread);
                float wakeReach = saturate((extent-foamEdge) / (extent-.14));
                float wash = smoothstep(0,1,wakeReach) * (1-cover);
                // Pore coverage can stay dense near a contact even as its colour recedes.
                float residue = max(sqrt(smoothstep(0,.85,contactFilm)), wash * (.58+.42*wash*wash));
                float amount = max(.52*residue, fresh);

                // A short shadow under the curling lip follows its irregular width.
                float back = smoothstep(.65,1.15,foamEdge/width) * (1-smoothstep(1.15,1.85,foamEdge/width));
                waterLight *= 1 - .16*back*(1-cover);
                pigment *= waterLight;
                if (amount > .03)
                {
                    // Keep the pores on the water as the breaker passes over them.
                    float t = _Surge.y;
                    float2 wake = p - float2(0,.045*t);
                    float2 current = float2(Noise(wake*1.15 + float2(.92,-.68)*t),
                                            Noise(wake*1.35 - float2(.72,.95)*t)) - .5;
                    float2 cell = wake + float2(.17,.18)*current;
                    float2 grain = float2(Noise(cell * float2(5,6)), Noise(cell * float2(19,21)));
                    float2 stream = cell * float2(4.65,5.75);
                    float a = Noise(mul(float2x2(.8,-.6,.6,.8),stream) + .32*grain);
                    float b = Noise(mul(float2x2(1.87,.82,-.82,1.87),stream) + a);

                    // As the film thins, small holes grow and merge. The ridges
                    // between them survive longest and finally break into flecks.
                    float pore = 3.1*abs(.66*a+.34*b-.5) + .54*abs(b-.5);
                    float threshold = clamp(pore + dot(.5-grain,float2(.22,.49)),.08,.86);
                    float coverage = smoothstep(threshold-.14,threshold+.14,amount);
                    // Measure the wake linearly from the rim (1) to the outer edge (0).
                    // A tangent over [-pi/4, pi/4] falls fastest at both ends.
                    float proximity = max(contactFilm,wakeReach * (1-cover));
                    float fade = .5 + .5*tan((proximity-.5)*1.57079633);
                    // Soften just the start of the thin film, leaving the dense rim intact.
                    fade *= 1 - .20*smoothstep(.67,1,proximity);
                    float opacity = coverage * max(smoothstep(0,.63,fresh),fade);
                    if (opacity > .01)
                    {
                        float light = lerp(dot(grain,float2(.45,.55)) + .07, .45*chop + .55*spray, fresh);
                        light += .26*(amount-.72);
                        light += lip * (.14*smoothstep(.06,.12,lift) - .12*_FoamSpread);
                        light -= .16*lip*smoothstep(.16,.36,level);
                        return Wet(lerp(pigment,Froth(light),opacity),opacity,slope,height,offset);
                    }
                }
                return Wet(pigment,0,slope,height,offset);
            }
            ENDCG
        }
        Pass
        {
            Name "PaintSurge"
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex Fullscreen
            #pragma fragment Paint
            float4 Paint(v2f_img i) : SV_Target
            {
                float4 paint = tex2Dlod(_SurgePaint, float4(i.uv,0,0));
                clip(paint.a - .5);
                return paint;
            }
            ENDCG
        }
        Pass
        {
            Name "ReflectLitTown"
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Reflect
            sampler2D _MainTex, _WetReceivers, _WetNormals;
            float _ReflectionStrength;

            float4 Reflect(v2f_img i) : SV_Target
            {
                float2 uv = i.uv;
                float4 lit = tex2Dlod(_MainTex,float4(uv,0,0));
                // Only gaps in the foam see a reflection. Search the exact wet mask
                // generated this frame, including crests and projected roof tops.
                if (tex2Dlod(_WetReceivers,float4(uv,0,0)).b != -1 || _Surge.w >= 1) return lit;
                const float reach = 1.4;
                float low = 0, high = 0;
                [loop] for (int n = 1; n <= 8; n++)
                {
                    high = n * (reach / 8);
                    float2 q = uv + float2(0,high/_Visible.w);
                    if (q.y >= 1) return lit;
                    if (tex2Dlod(_WetReceivers,float4(q,0,0)).b >= 0) break;
                    low = high;
                }
                if (low >= high) return lit;
                [unroll] for (int j = 0; j < 3; j++)
                {
                    float mid = (high+low)*.5;
                    float2 q = uv + float2(0,mid/_Visible.w);
                    if (tex2Dlod(_WetReceivers,float4(q,0,0)).b >= 0) high = mid;
                    else low = mid;
                }
                float2 ripple = tex2Dlod(_WetNormals,float4(uv,0,0)).xy * 2 - 1;
                float2 offset = float2(0,high*(1+1/.88)) + ripple*float2(.065,.018);
                float2 mirror = uv + offset / _Visible.zw;
                if (any(mirror <= 0) || any(mirror >= 1)) return lit;
                float4 source = tex2Dlod(_WetReceivers,float4(mirror,0,0));
                if (source.r <= .001 || source.b < 0) return lit;
                float fade = (1-smoothstep(.12,reach,high)) * (1-_Surge.w);
                float2 border = saturate(min(mirror,1-mirror)*64);
                float3 reflected = tex2Dlod(_MainTex,float4(mirror,0,0)).rgb * float3(.68,.84,.94);
                lit.rgb = lerp(lit.rgb,reflected,_ReflectionStrength*fade*border.x*border.y);
                return lit;
            }
            ENDCG
        }
    }
}

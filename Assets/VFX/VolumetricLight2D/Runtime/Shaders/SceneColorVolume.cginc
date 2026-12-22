#ifndef TIDAL_SCENE_COLOR_VOLUME
#define TIDAL_SCENE_COLOR_VOLUME

sampler3D _GradeA, _GradeB;
float4 _GradeParams;

float3 SceneGradeFromLab(float3 lab)
{
    float3 v = mul(float3x3(
        1,.39633778,.21580376,
        1,-.10556135,-.06385417,
        1,-.08948418,-1.29148555), lab);
    return max(0, mul(float3x3(
         4.07674166,-3.30771159,.23096993,
        -1.26843800, 2.60975740,-.34131940,
        -.00419609,-.70341861,1.70761470), v*v*v));
}

// Both the town and the surge supply daylight pigments. Exposure is applied by
// the caller after local shading. Already lit reflections must not pass through here.
float3 SceneGrade(float3 rgb, float3 gain, float3 clearGain)
{
    if (_GradeParams.y <= 0) return rgb * gain;
    float3 uvw = sqrt(saturate(rgb)) * _GradeParams.z + _GradeParams.w;
    float3 a = tex3Dlod(_GradeA, float4(uvw,0)).rgb;
    float3 b = tex3Dlod(_GradeB, float4(uvw,0)).rgb;
    float3 graded = SceneGradeFromLab(lerp(a,b,_GradeParams.x));
    float3 relative = gain / max(.001, clearGain);
    graded = graded * relative + max(0,rgb-1) * gain;
    return lerp(rgb * gain, graded, _GradeParams.y);
}

#endif

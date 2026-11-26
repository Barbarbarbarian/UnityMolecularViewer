// Molecular Viewer — shared core for the vertex-colored molecular surface.
// Base color comes from mesh vertex colors (per-vertex nearest-atom
// element/chain color baked by MolecularSurfaceBuilder), lit with the scene's
// lights — the key light plus every additional per-pixel light — over SH
// ambient, and participates in SSAO via the standard depth.

#ifndef MOLECULARVIEWER_SURFACE_LIT_INCLUDED
#define MOLECULARVIEWER_SURFACE_LIT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/AmbientOcclusion.hlsl"

float _SpecularStrength;
float _Alpha;

// SASA burial AO: one byte per surface vertex (255 = exposed, darker = more buried), laid
// out row by row. The vertex shader picks its own factor by vertex id, so the surface mesh
// asset is neither copied nor modified. Fed through a MaterialPropertyBlock — together
// with the texture size, because Unity only auto-fills *_TexelSize for shader Properties.
TEXTURE2D(_BurialTex);
SAMPLER(sampler_BurialTex);
float4 _BurialTexSize;   // (1 / width, 1 / height, width, height)
float _BurialOn;

struct Attributes
{
    float4 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float4 color : COLOR;
};

struct Varyings
{
    float4 positionCS : SV_POSITION;
    float3 normalWS : TEXCOORD0;
    float3 posWS : TEXCOORD1;
    float4 color : TEXCOORD2;
};

Varyings SurfaceVert(Attributes input, uint vertexID : SV_VertexID)
{
    Varyings o;
    // explicit homogeneous coordinate: a bare float3 in a 4x4 mul leaves w to the
    // compiler's vector promotion (0 here), which drops the object's translation —
    // the surface then rendered at the world origin, rotated but never moved
    float3 posWS = mul(GetObjectToWorldMatrix(), float4(input.positionOS.xyz, 1.0)).xyz;
    o.positionCS = mul(UNITY_MATRIX_VP, float4(posWS, 1.0));
    o.normalWS = normalize(mul((float3x3)GetObjectToWorldMatrix(), input.normalOS));
    o.posWS = posWS;

    float burial = 1.0;
    if (_BurialOn > 0.5)
    {
        uint width = (uint)(_BurialTexSize.z + 0.5);
        float2 cell = float2((float)(vertexID % width), (float)(vertexID / width));
        burial = SAMPLE_TEXTURE2D_LOD(_BurialTex, sampler_BurialTex, (cell + 0.5) * _BurialTexSize.xy, 0).r;
    }
    o.color = float4(input.color.rgb * burial, input.color.a);
    return o;
}

// What one light leaves on the surface: diffuse (already wrapped or clamped by the
// caller, so it arrives as a factor) and a Blinn highlight.
float3 SurfaceLit(float3 albedo, float3 nWS, float3 viewWS, float3 lightDir, float3 lightColor, float diffuse)
{
    float specular = pow(saturate(dot(nWS, normalize(lightDir + viewWS))), 32.0) * _SpecularStrength;
    return albedo * diffuse * lightColor + specular * lightColor;
}

float4 SurfaceShade(Varyings i)
{
    float3 nWS = normalize(i.normalWS);
    float3 viewWS = normalize(_WorldSpaceCameraPos - i.posWS);
    float rim = pow(1.0 - saturate(dot(nWS, viewWS)), 2.5) * 0.12;

    // The scene's lighting, taken the way the other representations take it. The key
    // light (the scene's sun) honours its culling mask like Lit does and is shaded
    // close to Lambert — a tenth of wrap keeps the terminator from going hard; every
    // additional per-pixel light — directional, point or spot, with its distance
    // attenuation — hits at full Lambert contrast.
    // A plain loop rather than URP's LIGHT_LOOP_BEGIN: that macro needs an `inputData`
    // struct in scope under Forward+. There GetAdditionalLightsCount() is 0 and nothing runs.
    Light mainLight = GetMainLight();
    float3 lightDir = normalize(mainLight.direction);
    float diffuse = saturate(dot(nWS, lightDir)) * 0.9 + 0.1;
    float3 direct = SurfaceLit(i.color.rgb, nWS, viewWS, lightDir,
                               mainLight.color * mainLight.distanceAttenuation, diffuse);

    int lightCount = GetAdditionalLightsCount();
    for (int lightIndex = 0; lightIndex < lightCount; ++lightIndex)
    {
        Light light = GetAdditionalPerObjectLight(GetPerObjectLightIndex(lightIndex), i.posWS);
        float ndl = saturate(dot(nWS, light.direction));
        direct += SurfaceLit(i.color.rgb, nWS, viewWS, light.direction,
                             light.color * light.distanceAttenuation, ndl);
    }
    direct += i.color.rgb * rim;

    // ambient: the scene's light-probe gradient, one to one, over a small floor
    float3 giTerm = i.color.rgb * (SampleSH(nWS) + 0.04);

    // URP SSAO global texture, split like Lit — see AtomImpostorPass.hlsl.
    AmbientOcclusionFactor ao = GetScreenSpaceAmbientOcclusion(GetNormalizedScreenSpaceUV(i.positionCS));
    direct *= ao.directAmbientOcclusion;
    giTerm *= ao.indirectAmbientOcclusion;

    return float4(giTerm + direct, _Alpha);
}

#endif // MOLECULARVIEWER_SURFACE_LIT_INCLUDED

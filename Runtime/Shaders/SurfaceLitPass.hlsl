// Molecular Viewer — shared core for the vertex-colored molecular surface.
// Base color comes from mesh vertex colors (per-vertex nearest-atom
// element/chain color baked by MolecularSurfaceBuilder), lit with the main
// light plus SH ambient, and participates in SSAO via the standard depth.

#ifndef MOLECULARVIEWER_SURFACE_LIT_INCLUDED
#define MOLECULARVIEWER_SURFACE_LIT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/AmbientOcclusion.hlsl"

float _SpecularStrength;
float _Alpha;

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

Varyings SurfaceVert(Attributes input)
{
    Varyings o;
    // explicit homogeneous coordinate: a bare float3 in a 4x4 mul leaves w to the
    // compiler's vector promotion (0 here), which drops the object's translation —
    // the surface then rendered at the world origin, rotated but never moved
    float3 posWS = mul(GetObjectToWorldMatrix(), float4(input.positionOS.xyz, 1.0)).xyz;
    o.positionCS = mul(UNITY_MATRIX_VP, float4(posWS, 1.0));
    o.normalWS = normalize(mul((float3x3)GetObjectToWorldMatrix(), input.normalOS));
    o.posWS = posWS;
    o.color = input.color;
    return o;
}

float4 SurfaceShade(Varyings i)
{
    float3 nWS = normalize(i.normalWS);
    float3 viewWS = normalize(_WorldSpaceCameraPos - i.posWS);

    Light mainLight = GetMainLight();
    float3 lightDir = normalize(mainLight.direction);
    float3 lightColor = mainLight.color;

    float diffuse = saturate(dot(nWS, lightDir)) * 0.7 + 0.2;
    float3 halfDir = normalize(lightDir + viewWS);
    float specular = pow(saturate(dot(nWS, halfDir)), 32.0) * _SpecularStrength;
    float rim = pow(1.0 - saturate(dot(nWS, viewWS)), 2.5) * 0.12;

    half3 ambient = SampleSH(nWS);
    float3 giTerm = i.color.rgb * (ambient * 0.3 + 0.12);
    float3 direct = i.color.rgb * diffuse * lightColor
                  + specular * lightColor
                  + i.color.rgb * rim;

    // URP SSAO global texture, split like Lit — see AtomImpostorPass.hlsl.
    AmbientOcclusionFactor ao = GetScreenSpaceAmbientOcclusion(GetNormalizedScreenSpaceUV(i.positionCS));
    direct *= ao.directAmbientOcclusion;
    giTerm *= ao.indirectAmbientOcclusion;

    return float4(giTerm + direct, _Alpha);
}

#endif // MOLECULARVIEWER_SURFACE_LIT_INCLUDED

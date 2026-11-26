// Molecular Viewer — shared impostor core for opaque/transparent atom shaders.
//
// Each atom is a camera-facing view-space quad expanded from SV_VertexID to the
// bounding box of its sphere's visible silhouette (AtomImpostorQuad.hlsl); the
// fragment stage ray-intersects the true sphere and outputs per-pixel depth
// (SV_Depth) so spheres inter-occlude exactly and act as proper occluders for
// SSAO (Depth source) and scene depth, and shades the hit with the scene's
// lighting — key light, additional per-pixel lights, light-probe ambient.

#ifndef MOLECULARVIEWER_ATOM_IMPOSTOR_INCLUDED
#define MOLECULARVIEWER_ATOM_IMPOSTOR_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/AmbientOcclusion.hlsl"
#include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/AtomImpostorQuad.hlsl"

StructuredBuffer<float4> _AtomPosRadius; // xyz = molecule-local position (scene units), w = radius
StructuredBuffer<float4> _AtomColor;     // rgb = CPK/chain color, a = per-chain alpha

// legacy-pipeline convention properties — CommandBuffer.DrawProcedural touches
// them internally; declaring them silences the per-draw warnings
CBUFFER_START(UnityPerMaterial)
float4 _Color;
CBUFFER_END
sampler2D _MainTex;

// per-subunit transform: the subunit GameObject's own local-to-world, which already
// composes the molecule root — moving or rotating the subunit OR the root moves its atoms
float4x4 _ObjectToWorld;

// atom radii sit in the vertex buffer, outside _ObjectToWorld: the subunit's scale
// (root × subunit) is passed separately so the spheres grow with their spacing
float _RadiusScale;

float _SpecularStrength;
float _RimStrength;

// two triangles covering the unit square: (0,1,2) (2,1,3)
static const float2 kCorners[6] =
{
    float2(-1.0, -1.0), float2(1.0, -1.0), float2(-1.0, 1.0),
    float2(-1.0, 1.0), float2(1.0, -1.0), float2(1.0, 1.0)
};

struct Varyings
{
    float4 positionCS : SV_POSITION;
    float3 posVS : TEXCOORD0;    // view-space position of this pixel on the quad
    float3 centerVS : TEXCOORD1; // view-space atom center
    float radius : TEXCOORD2;
    float4 color : TEXCOORD3;
};

            Varyings ImpostorVert(uint id : SV_VertexID)
            {
                Varyings o;
                uint atomIdx = id / 6u;
                float4 atom = _AtomPosRadius[atomIdx];

                // molecule-local -> world via the subunit transform (rotation/translation/scale;
                // the buffer stores molecule-local positions with radii in w)
                float3 worldPos = mul(_ObjectToWorld, float4(atom.xyz, 1.0)).xyz;
                float3 centerVS = mul(UNITY_MATRIX_V, float4(worldPos, 1.0)).xyz;
                float radius = atom.w * _RadiusScale;

                // quad plane: the center's own depth, but never nearer than the near clip
                // plane — a quad behind it is clipped away wholesale and the atom pops out
                float depth = max(-centerVS.z, _ProjectionParams.y * 1.05);
                // half-extent of the visible region at that depth; the Y entry is negative
                // when the projection is flipped for rendering into a texture
                float2 reach = depth / abs(float2(UNITY_MATRIX_P[0][0], UNITY_MATRIX_P[1][1]));
                float3 posVS = ImpostorQuadCorner(centerVS, radius, depth, reach, kCorners[id % 6u]);

                o.positionCS = mul(UNITY_MATRIX_P, float4(posVS, 1.0));
                o.posVS = posVS;
                o.centerVS = centerVS;
                o.radius = radius;
                o.color = _AtomColor[atomIdx];
                return o;
            }

// ray-sphere intersection in view space; discards non-hits.
// outputs hit point, view-space normal, and device depth [0,1].
void ImpostorHit(Varyings i, out float3 hitWS, out float3 nWS, out float depth)
{
    // view space: camera sits at the origin, ray dir = normalized view pos
    float3 rayDir = normalize(i.posVS);
    float3 oc = i.centerVS;

    // |t * rayDir - center|^2 = r^2  ->  t^2 - 2 t b + c = 0
    float b = dot(rayDir, oc);
    float cc = dot(oc, oc) - i.radius * i.radius;
    float disc = b * b - cc;
    clip(disc); // quad pixel misses the sphere

    float t = b - sqrt(disc);
    clip(t); // sphere behind the camera

    float3 hitVS = rayDir * t;
    float3 nVS = normalize(hitVS - oc);

    float4 hitCS = mul(UNITY_MATRIX_P, float4(hitVS, 1.0));
    float ndc = hitCS.z / hitCS.w;
    #if UNITY_REVERSED_Z
        depth = ndc;                 // reversed-Z: near = 1, already [0,1]
    #else
        depth = ndc * 0.5 + 0.5;
    #endif

    hitWS = mul(UNITY_MATRIX_I_V, float4(hitVS, 1.0)).xyz;
    nWS = normalize(mul((float3x3)UNITY_MATRIX_I_V, nVS));
}

// What one light leaves on the sphere: diffuse (already wrapped or clamped by the
// caller, so it arrives as a factor) and a Blinn highlight.
float3 ImpostorLit(float3 albedo, float3 nWS, float3 viewWS, float3 lightDir, float3 lightColor, float diffuse)
{
    float specular = pow(saturate(dot(nWS, normalize(lightDir + viewWS))), 40.0) * _SpecularStrength;
    return albedo * diffuse * lightColor + specular * lightColor;
}

float4 ImpostorShade(Varyings i)
{
    float3 hitWS, nWS; float depth;
    ImpostorHit(i, hitWS, nWS, depth);

    float3 viewWS = normalize(_WorldSpaceCameraPos - hitWS);

    // The scene's lighting, taken the way the other representations take it. The key
    // light (the scene's sun) honours its culling mask like Lit does and is shaded
    // close to Lambert — a tenth of wrap keeps the terminator from going hard; every
    // additional per-pixel light — directional, point or spot, with its distance
    // attenuation — hits at full Lambert contrast.
    // A plain loop rather than URP's LIGHT_LOOP_BEGIN: that macro needs an `inputData`
    // struct in scope under Forward+. There GetAdditionalLightsCount() is 0 and the
    // loop simply does not run.
    Light mainLight = GetMainLight();
    float3 lightDir = normalize(mainLight.direction);
    float diffuse = saturate(dot(nWS, lightDir)) * 0.9 + 0.1;
    float3 direct = ImpostorLit(i.color.rgb, nWS, viewWS, lightDir,
                                mainLight.color * mainLight.distanceAttenuation, diffuse);

    int lightCount = GetAdditionalLightsCount();
    for (int lightIndex = 0; lightIndex < lightCount; ++lightIndex)
    {
        Light light = GetAdditionalPerObjectLight(GetPerObjectLightIndex(lightIndex), hitWS);
        float ndl = saturate(dot(nWS, light.direction));
        direct += ImpostorLit(i.color.rgb, nWS, viewWS, light.direction,
                              light.color * light.distanceAttenuation, ndl);
    }

    // ambient: the scene's light-probe gradient, one to one — sky above, ground below —
    // over a floor that keeps the underside readable, plus a rim lift on the silhouette
    float3 rim = _RimStrength * pow(1.0 - saturate(dot(nWS, viewWS)), 2.5);
    float3 ambient = i.color.rgb * (0.06 + SampleSH(nWS) + rim);
    // URP SSAO publishes a global occlusion texture + the _SCREEN_SPACE_OCCLUSION
    // keyword; split like Lit does — ambient/GI occluded fully, direct light
    // scaled by the SSAO Direct Lighting Strength slider. No-op (factors = 1)
    // unless the pass ran and the variant is compiled in.
    AmbientOcclusionFactor ao = GetScreenSpaceAmbientOcclusion(GetNormalizedScreenSpaceUV(i.positionCS));
    direct *= ao.directAmbientOcclusion;
    ambient *= ao.indirectAmbientOcclusion;

    return float4(direct + ambient, i.color.a);
}

float ImpostorDepthOnly(Varyings i)
{
    float3 hitWS, nWS; float depth;
    ImpostorHit(i, hitWS, nWS, depth);
    return depth;
}

#endif // MOLECULARVIEWER_ATOM_IMPOSTOR_INCLUDED

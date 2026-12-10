// Molecular Viewer — shared impostor core for opaque/transparent atom shaders.
//
// Each atom is a camera-facing view-space quad expanded from SV_VertexID to the
// bounding box of its sphere's visible silhouette (AtomImpostorQuad.hlsl); the
// fragment stage ray-intersects the true sphere, outputs per-pixel depth
// (SV_Depth) so spheres inter-occlude exactly and act as proper occluders for
// scene depth, and shades the hit with the scene's lighting — key light,
// additional per-pixel lights, light-probe ambient.
//
// Shadows go both ways. The forward pass reads the shadow maps the way Lit does
// (key light cascades, the shadow-casting additional light), so whatever casts
// in the scene — ribbons, props, the atoms themselves — shades the atoms. And
// the opaque shader has a ShadowCaster pass: URP renders its shadow maps as
// plain depth targets, so the caster writes the hit depth exactly like DepthOnly
// does, and the sphere casts as perfect a silhouette as it draws.

#ifndef MOLECULARVIEWER_ATOM_IMPOSTOR_INCLUDED
#define MOLECULARVIEWER_ATOM_IMPOSTOR_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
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

// A perspective matrix leaves w to the depth (its last row is 0 0 1 0), an orthographic
// one emits w = 1 (0 0 0 1). In HLSL's column-major indexing that element is [3][3].
bool ImpostorOrthographicProjection()
{
    return UNITY_MATRIX_P[3][3] > 0.5;
}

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
                float3 posVS;
                if (ImpostorOrthographicProjection())
                {
                    // seen along parallel rays the silhouette is the sphere's own disc and
                    // the quad its square; the tangent-conic sizing below is a perspective
                    // notion and would, from these rays, draw the sphere too large
                    posVS = float3(centerVS.xy + kCorners[id % 6u] * radius, -depth);
                }
                else
                {
                    // half-extent of the visible region at that depth; the Y entry is negative
                    // when the projection is flipped for rendering into a texture
                    float2 reach = depth / abs(float2(UNITY_MATRIX_P[0][0], UNITY_MATRIX_P[1][1]));
                    posVS = ImpostorQuadCorner(centerVS, radius, depth, reach, kCorners[id % 6u]);
                }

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
    // view space: the camera sits at the origin, ray dir = normalized view pos
    float3 rayDir, rayOrigin = float3(0.0, 0.0, 0.0), oc = i.centerVS;
    if (ImpostorOrthographicProjection())
    {
        // parallel rays down the view axis, one from every point of the quad
        rayDir = float3(0.0, 0.0, -1.0);
        rayOrigin = float3(i.posVS.xy, 0.0);
        oc -= rayOrigin;
    }
    else
    {
        rayDir = normalize(i.posVS);
    }

    // |t * rayDir - center|^2 = r^2  ->  t^2 - 2 t b + c = 0
    float b = dot(rayDir, oc);
    float cc = dot(oc, oc) - i.radius * i.radius;
    float disc = b * b - cc;
    clip(disc); // quad pixel misses the sphere

    float t = b - sqrt(disc);
    clip(t); // sphere behind the camera

    float3 hitVS = rayOrigin + rayDir * t;
    float3 nVS = normalize(hitVS - i.centerVS);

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

// ---------------------------------------------------------------------------------------------
// The key light's shadow on a sphere, fetch by fetch against the sphere's own wall.
//
// A shadow map holds one depth per texel, the nearest caster along the ray through the
// texel's centre, and the usual lookup compares the receiver's own depth with it. On a
// curved surface the two disagree by the curvature within a texel: an atom is small next
// to a cascade's texels, so with the usual bias its own wall reads nearer than itself
// over most of its lit side — the atom shades itself. A sphere is convex, though: nothing
// of it can be in its own shadow. So each comparison is also made against the nearest
// wall of the sphere among the texels the fetch covers — whatever the map holds in front
// of that is another object; the sphere itself never is — but never deeper than the lit
// point itself, so that nothing standing behind the lit point counts either. The filters,
// the weights and the fade are URP's own (SampleShadowmap), so the soft-shadow quality
// setting reads the same here.

struct SphereShadowLookup
{
    float4 center;           // the sphere's centre in its cascade: xy in texels, z in the map's depth
    float2 mapSize;          // the map's resolution
    float2 texelWorld;       // world units per texel, per axis
    float towardsLightDepth; // how much the map's depth gains per world unit stepped towards the light
    float radius;
    float receiverDepth;     // the lit point's own depth in the map
};

// The depth one bilinear fetch at `uv` is compared against: the nearer to the light of
// the lit point's own depth and the nearest wall of the sphere among the four texels the
// fetch covers — at the limb, where the fetch lies beside the sphere, that wall is the
// sphere's tangent plane. The wall is what keeps the sphere from shading itself; the
// lit point's depth is what keeps anything standing behind the lit point from shading
// it, which the wall alone would let through wherever the sphere falls away from the
// light faster than the point does. Where the sphere's wall is nowhere nearer than the
// lit point — most of the lit side — this is URP's own lookup, to the bit.
// The reference is taken a hair nearer the light than it comes out: the caster's own
// record of the wall arrives along another arithmetic path and through the depth format's
// quantisation, and the two must not come out on the wrong side of each other. (A 16-bit
// map steps by 1.5e-5; this leaves room for two steps, which costs a shadow no deeper
// than a ten-thousandth of the cascade.)
#define SPHERE_SHADOW_SLACK 4e-5

real SphereShadowFetchDepth(SphereShadowLookup k, float2 uv)
{
    float2 fetch = uv * k.mapSize;
    float2 first = floor(fetch - 0.5) + 0.5 - k.center.xy; // the four texel centres the fetch covers
    float2 second = first + 1.0;
    float2 nearest = float2(abs(first.x) < abs(second.x) ? first.x : second.x,
                            abs(first.y) < abs(second.y) ? first.y : second.y);
    float2 lateral = nearest * k.texelWorld;
    float r2 = k.radius * k.radius, rho2 = dot(lateral, lateral);
    // The map's depth grows towards the light where towardsLightDepth is positive, away
    // from it where negative: the nearer of two depths is the larger there, the smaller here
    float wall = k.center.z + k.towardsLightDepth * sqrt(max(r2 - rho2, 0.0));
    return (k.towardsLightDepth > 0.0 ? max(wall, k.receiverDepth) : min(wall, k.receiverDepth))
           + SPHERE_SHADOW_SLACK * sign(k.towardsLightDepth);
}

#define SPHERE_SHADOW_FETCH(k, uv)                                                                                   \
    real(SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture, sampler_LinearClampCompare,                          \
                                 float3((uv), SphereShadowFetchDepth((k), (uv)))))

real SphereShadowFilteredLowQuality(SphereShadowLookup k, float4 shadowCoord, ShadowSamplingData samplingData)
{
    real4 attenuation4;
    attenuation4.x = SPHERE_SHADOW_FETCH(k, shadowCoord.xy + samplingData.shadowOffset0.xy);
    attenuation4.y = SPHERE_SHADOW_FETCH(k, shadowCoord.xy + samplingData.shadowOffset0.zw);
    attenuation4.z = SPHERE_SHADOW_FETCH(k, shadowCoord.xy + samplingData.shadowOffset1.xy);
    attenuation4.w = SPHERE_SHADOW_FETCH(k, shadowCoord.xy + samplingData.shadowOffset1.zw);
    return dot(attenuation4, real(0.25));
}

real SphereShadowFilteredMediumQuality(SphereShadowLookup k, float4 shadowCoord, ShadowSamplingData samplingData)
{
    real fetchesWeights[9];
    real2 fetchesUV[9];
    SampleShadow_ComputeSamples_Tent_5x5(samplingData.shadowmapSize, shadowCoord.xy, fetchesWeights, fetchesUV);
    real attenuation = 0.0;
    [unroll] for (int i = 0; i < 9; i++)
        attenuation += fetchesWeights[i] * SPHERE_SHADOW_FETCH(k, fetchesUV[i]);
    return attenuation;
}

real SphereShadowFilteredHighQuality(SphereShadowLookup k, float4 shadowCoord, ShadowSamplingData samplingData)
{
    real fetchesWeights[16];
    real2 fetchesUV[16];
    SampleShadow_ComputeSamples_Tent_7x7(samplingData.shadowmapSize, shadowCoord.xy, fetchesWeights, fetchesUV);
    real attenuation = 0.0;
    [unroll] for (int i = 0; i < 16; i++)
        attenuation += fetchesWeights[i] * SPHERE_SHADOW_FETCH(k, fetchesUV[i]);
    return attenuation;
}

// The soft-shadow filters at the quality the settings ask for, as SampleShadowmapFiltered.
real SphereShadowFiltered(SphereShadowLookup k, float4 shadowCoord, ShadowSamplingData samplingData)
{
    real attenuation = real(1.0);
    if (samplingData.softShadowQuality == SOFT_SHADOW_QUALITY_LOW)
        attenuation = SphereShadowFilteredLowQuality(k, shadowCoord, samplingData);
    else if (samplingData.softShadowQuality == SOFT_SHADOW_QUALITY_MEDIUM)
        attenuation = SphereShadowFilteredMediumQuality(k, shadowCoord, samplingData);
    else
        attenuation = SphereShadowFilteredHighQuality(k, shadowCoord, samplingData);
    return attenuation;
}

// The key light's realtime shadow at a point of a sphere (0 = shaded, 1 = lit).
half SphereMainLightShadow(float4 shadowCoord, float3 positionWS, float3 centerWS, float radius, float3 lightDirWS)
{
    ShadowSamplingData samplingData = GetMainLightShadowSamplingData();
    half4 shadowParams = GetMainLightShadowParams();
    real attenuation;

#if !defined(MAIN_LIGHT_CALCULATE_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_SCREEN)
    // out of the map's reach, or screen-space shadows — those URP computes for the depth
    // buffer, with no say over the depth it compares
    attenuation = MainLightRealtimeShadow(shadowCoord);
#else
    #ifdef _MAIN_LIGHT_SHADOWS_CASCADE
        half cascadeIndex = ComputeCascadeIndex(positionWS);
    #else
        half cascadeIndex = half(0.0);
    #endif
    float4x4 worldToShadow = _MainLightWorldToShadow[cascadeIndex];

    SphereShadowLookup lookup;
    float4 center = mul(worldToShadow, float4(centerWS, 1.0));
    lookup.center = float4(center.xy * samplingData.shadowmapSize.zw, center.z, 0.0);
    lookup.mapSize = samplingData.shadowmapSize.zw;
    lookup.texelWorld = 1.0 / (float2(length(worldToShadow._m00_m01_m02), length(worldToShadow._m10_m11_m12))
                               * samplingData.shadowmapSize.zw);
    lookup.towardsLightDepth = dot(worldToShadow._m20_m21_m22, lightDirWS);
    lookup.radius = radius;
    lookup.receiverDepth = shadowCoord.z;

    // SampleShadowmap's choice of filter, keyword by keyword
    #if defined(_SHADOWS_SOFT_LOW)
        attenuation = SphereShadowFilteredLowQuality(lookup, shadowCoord, samplingData);
    #elif defined(_SHADOWS_SOFT_MEDIUM)
        attenuation = SphereShadowFilteredMediumQuality(lookup, shadowCoord, samplingData);
    #elif defined(_SHADOWS_SOFT_HIGH)
        attenuation = SphereShadowFilteredHighQuality(lookup, shadowCoord, samplingData);
    #elif defined(_SHADOWS_SOFT)
        if (shadowParams.y > SOFT_SHADOW_QUALITY_OFF)
            attenuation = SphereShadowFiltered(lookup, shadowCoord, samplingData);
        else
            attenuation = SPHERE_SHADOW_FETCH(lookup, shadowCoord.xy);
    #else
        attenuation = SPHERE_SHADOW_FETCH(lookup, shadowCoord.xy);
    #endif
    attenuation = LerpWhiteTo(attenuation, shadowParams.x);
    attenuation = BEYOND_SHADOW_FAR(shadowCoord) ? 1.0 : attenuation;
#endif

    // nothing baked to fall back on; the shadow still fades out at the shadow distance
    half shadowFade = GetMainLightShadowFade(positionWS);
    return MixRealtimeAndBakedShadows(half(attenuation), half(1.0), shadowFade);
}

// What the forward passes write: the shaded sphere, and under it the depth of its surface.
// The quad's own flat depth would be written otherwise, and a sphere's centre — not its
// surface — would decide which of two overlapping atoms is in front: the atom whose
// centre is nearer draws over the rim of the other, with a sliver of surface that lies
// behind it. Nothing shows of that without shadows; with them the sliver is exactly
// where the other atom shades it, a thin dark seam along every contact.
struct ImpostorOutput
{
    float4 color : SV_Target;
    float depth : SV_Depth;
};

float4 ImpostorShade(Varyings i, out float depth)
{
    float3 hitWS, nWS;
    ImpostorHit(i, hitWS, nWS, depth);

    // towards the camera — the one eye under a perspective projection, the view axis
    // under an orthographic one
    float3 viewWS = ImpostorOrthographicProjection() ? mul((float3x3)UNITY_MATRIX_I_V, float3(0.0, 0.0, 1.0))
                                                     : normalize(_WorldSpaceCameraPos - hitWS);

    // The scene's lighting, taken the way the other representations take it. The key
    // light (the scene's sun) honours its culling mask like Lit does and is shaded
    // close to Lambert — a tenth of wrap keeps the terminator from going hard; every
    // additional per-pixel light — directional, point or spot, with its distance
    // attenuation — hits at full Lambert contrast.
    // A plain loop rather than URP's LIGHT_LOOP_BEGIN: that macro needs an `inputData`
    // struct in scope under Forward+. There GetAdditionalLightsCount() is 0 and the
    // loop simply does not run.
    //
    // Shadows ride on the direct light only, realtime maps exactly as Lit samples them:
    // cascades, soft filtering and the fade at the shadow distance. The key light's shadow
    // on the atom goes through SphereMainLightShadow — against the atom's own wall, so
    // that it never shades itself; the one additional light that casts through URP's own
    // lookup, with a shadow mask of one and empty probe channels for "nothing baked": atoms
    // take no lightmaps.
    const half4 kNoBakedShadow = half4(1, 1, 1, 1), kNoProbeChannels = half4(0, 0, 0, 0);
    Light mainLight = GetMainLight();
    mainLight.shadowAttenuation = SphereMainLightShadow(TransformWorldToShadowCoord(hitWS), hitWS,
                                                        hitWS - nWS * i.radius, i.radius, mainLight.direction);
    float3 lightDir = normalize(mainLight.direction);
    float diffuse = saturate(dot(nWS, lightDir)) * 0.9 + 0.1;
    float3 direct = ImpostorLit(i.color.rgb, nWS, viewWS, lightDir,
                                mainLight.color * (mainLight.distanceAttenuation * mainLight.shadowAttenuation), diffuse);

    int lightCount = GetAdditionalLightsCount();
    for (int lightIndex = 0; lightIndex < lightCount; ++lightIndex)
    {
        int perObjectLightIndex = GetPerObjectLightIndex(lightIndex);
        Light light = GetAdditionalPerObjectLight(perObjectLightIndex, hitWS);
        light.shadowAttenuation = AdditionalLightShadow(perObjectLightIndex, hitWS, light.direction,
                                                        kNoBakedShadow, kNoProbeChannels);
        float ndl = saturate(dot(nWS, light.direction));
        direct += ImpostorLit(i.color.rgb, nWS, viewWS, light.direction,
                              light.color * (light.distanceAttenuation * light.shadowAttenuation), ndl);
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

// ---------------------------------------------------------------------------------------------
// Shadow caster. View space is the light's here: URP binds the light's own matrices per
// shadow slice (ShadowUtils.RenderShadowSlice) and tells the pass where the light is
// (_LightDirection, _LightPosition — set by ShadowUtils.SetupShadowCasterConstantBuffer).
// The quad now faces the light and carries the sphere's silhouette seen from it — a disc
// under a directional light's orthographic projection, the perspective sizing for a spot
// or a point light — and the fragment writes the depth of the hit, which is all a shadow
// map is made of.

float3 _LightDirection; // direction from the scene towards the light (directional lights)
float3 _LightPosition;  // world position of a spot or point light

struct ShadowVaryings
{
    float4 positionCS : SV_POSITION;
    float3 posVS : TEXCOORD0;    // view-space position of this pixel on the quad
    float3 centerVS : TEXCOORD1; // view-space atom center
    float radius : TEXCOORD2;
};

ShadowVaryings ImpostorShadowVert(uint id : SV_VertexID)
{
    ShadowVaryings o;
    uint atomIdx = id / 6u;
    float4 atom = _AtomPosRadius[atomIdx];
    float2 corner = kCorners[id % 6u];

    float3 worldPos = mul(_ObjectToWorld, float4(atom.xyz, 1.0)).xyz;
    float3 centerVS = mul(UNITY_MATRIX_V, float4(worldPos, 1.0)).xyz;
    float radius = atom.w * _RadiusScale;

    float4 positionCS;
    if (ImpostorOrthographicProjection())
    {
        // seen along parallel rays, the silhouette is simply the sphere's disc: radius r
        // around the centre, on the plane through it
        float4 centerCS = mul(UNITY_MATRIX_P, float4(centerVS, 1.0));
        positionCS = centerCS + float4(corner * radius * float2(UNITY_MATRIX_P[0][0], UNITY_MATRIX_P[1][1]), 0.0, 0.0);
        o.posVS = centerVS + float3(corner * radius, 0.0);
    }
    else
    {
        // the light sits at the view-space origin. The camera-facing sizing collapses the
        // quad when the eye is inside the sphere — from inside a camera every hit is behind
        // it — but a light inside an atom still has its far wall to record, over all it can
        // see: the frustum's own extent on some plane in front of the light.
        if (dot(centerVS, centerVS) <= radius * radius)
        {
            float plane = max(radius, 1e-4);
            float2 reach = plane / abs(float2(UNITY_MATRIX_P[0][0], UNITY_MATRIX_P[1][1]));
            o.posVS = float3(corner * reach, -plane);
        }
        else
        {
            float depth = -centerVS.z;
            float2 reach = depth / abs(float2(UNITY_MATRIX_P[0][0], UNITY_MATRIX_P[1][1]));
            o.posVS = ImpostorQuadCorner(centerVS, radius, depth, reach, corner);
        }
        positionCS = mul(UNITY_MATRIX_P, float4(o.posVS, 1.0));
    }

    // Pin the quad inside the slice's depth range. A sphere may straddle the near or the
    // far plane of a cascade, and a quad on the far side of either would be clipped away
    // whole — taking with it the part of the sphere that does lie in the slice. The
    // fragment works from posVS, which this leaves untouched, and writes the true depth.
#if UNITY_REVERSED_Z
    positionCS.z = clamp(positionCS.z, 0.0, positionCS.w * UNITY_NEAR_CLIP_VALUE);
#else
    positionCS.z = clamp(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE, positionCS.w);
#endif

    o.positionCS = positionCS;
    o.centerVS = centerVS;
    o.radius = radius;
    return o;
}

float ImpostorShadowDepth(ShadowVaryings i)
{
    float3 rayDir, rayOrigin = float3(0.0, 0.0, 0.0), oc = i.centerVS;
    bool orthographic = ImpostorOrthographicProjection();
    if (orthographic)
    {
        // parallel rays down the view axis, one from every point of the quad
        rayDir = float3(0.0, 0.0, -1.0);
        rayOrigin = i.posVS;
        oc -= rayOrigin;
    }
    else
    {
        rayDir = normalize(i.posVS); // the light is the view-space origin
    }

    float b = dot(rayDir, oc);
    float cc = dot(oc, oc) - i.radius * i.radius;
    float disc = b * b - cc;
    clip(disc); // quad pixel misses the sphere

    // The near root is the wall facing the light — along parallel rays it has a negative t,
    // it points back towards the light, so only a ray from the light can miss it. With a
    // light inside the sphere there is no near wall: the far one is what shades everything
    // beyond, and it has to be picked before the miss test, which its near root would fail.
    float root = sqrt(disc);
    float t = b - root;
    if (!orthographic)
    {
        if (cc < 0.0) t = b + root;
        clip(t);
    }

    float3 hitVS = rayOrigin + rayDir * t;
    float3 nVS = normalize(hitVS - i.centerVS);

    // The bias URP's own casters get (ApplyShadowBias), applied where the sphere's true
    // normal is known rather than a vertex's: the Light Inspector's bias values mean the
    // same for atoms as for everything else. Both directions point at the light.
    float3 lightDirVS;
#if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
    lightDirVS = normalize(mul(UNITY_MATRIX_V, float4(_LightPosition, 1.0)).xyz - hitVS);
#else
    lightDirVS = mul((float3x3)UNITY_MATRIX_V, _LightDirection);
#endif
    float invNdotL = 1.0 - saturate(dot(lightDirVS, nVS));
    hitVS += lightDirVS * _ShadowBias.x + nVS * (invNdotL * _ShadowBias.y);

    float4 hitCS = mul(UNITY_MATRIX_P, float4(hitVS, 1.0));
    float ndc = hitCS.z / hitCS.w;
    #if UNITY_REVERSED_Z
        return saturate(ndc);       // reversed-Z: near = 1, already [0,1]
    #else
        return saturate(ndc * 0.5 + 0.5);
    #endif
}

#endif // MOLECULARVIEWER_ATOM_IMPOSTOR_INCLUDED

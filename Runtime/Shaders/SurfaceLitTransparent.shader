// Molecular Viewer — vertex-colored molecular surface (transparent).
// Single mesh with backface culling blends acceptably without CPU sorting;
// keep the payload inside opaque-rendered so depth culling hides the far side.
// Receives the realtime shadows of every light that casts; casts none — a faded
// surface is on URP's transparent path, which is left out of the shadow maps.

Shader "MolecularViewer/SurfaceLitTransparent"
{
    Properties
    {
        _SpecularStrength("Specular Strength", Range(0, 1)) = 0.3
        _Alpha("Alpha", Range(0, 1)) = 0.35
    }
    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent"
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 3.5
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma vertex SurfaceVert
            #pragma fragment Frag

            // the screen-space shadow map is drawn for opaque geometry: like Lit's
            // transparent surfaces, this one keeps reading the shadow maps themselves
            #define _SURFACE_TYPE_TRANSPARENT
            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/SurfaceLitPass.hlsl"

            float4 Frag(Varyings i) : SV_Target
            {
                return SurfaceShade(i);
            }
            ENDHLSL
        }
    }
}

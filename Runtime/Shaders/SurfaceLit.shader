// Molecular Viewer — vertex-colored molecular surface (opaque).
// Receives the realtime shadows of every light that casts, and casts them
// itself (the ShadowCaster pass below).

Shader "MolecularViewer/SurfaceLit"
{
    Properties
    {
        _SpecularStrength("Specular Strength", Range(0, 1)) = 0.3
        _Alpha("Alpha", Range(0, 1)) = 1.0
    }
    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma vertex SurfaceVert
            #pragma fragment Frag

            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/SurfaceLitPass.hlsl"

            float4 Frag(Varyings i) : SV_Target
            {
                return float4(SurfaceShade(i).rgb, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            Cull Back
            ZWrite On
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex SurfaceVert
            #pragma fragment FragDepth

            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/SurfaceLitPass.hlsl"

            void FragDepth(Varyings i) { }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            Cull Back
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.5
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma vertex SurfaceShadowVert
            #pragma fragment SurfaceShadowFrag

            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/SurfaceLitPass.hlsl"
            ENDHLSL
        }
    }
}

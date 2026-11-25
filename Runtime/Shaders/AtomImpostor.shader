// Molecular Viewer — opaque atom impostors (spacefill, default).
// Forward pass with ZWrite On + DepthOnly pass (per-pixel sphere depth) so
// atoms are proper occluders for SSAO (Depth source) and depth-based effects.

Shader "MolecularViewer/AtomImpostor"
{
    Properties
    {
        _Color("_Color", Color) = (1, 1, 1, 1)
        _MainTex("_MainTex", 2D) = "white" {}
        _SpecularStrength("Specular Strength", Range(0, 1)) = 0.35
        _RimStrength("Rim Strength", Range(0, 1)) = 0.18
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

            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma vertex ImpostorVert
            #pragma fragment Frag

            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/AtomImpostorPass.hlsl"

            float4 Frag(Varyings i) : SV_Target
            {
                return float4(ImpostorShade(i).rgb, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            Cull Off
            ZWrite On
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ImpostorVert
            #pragma fragment FragDepth

            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/AtomImpostorPass.hlsl"

            float FragDepth(Varyings i) : SV_Depth
            {
                return ImpostorDepthOnly(i);
            }
            ENDHLSL
        }
    }
}

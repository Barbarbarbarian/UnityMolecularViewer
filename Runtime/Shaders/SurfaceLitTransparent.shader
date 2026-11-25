// Molecular Viewer — vertex-colored molecular surface (transparent).
// Single mesh with backface culling blends acceptably without CPU sorting;
// keep the payload inside opaque-rendered so depth culling hides the far side.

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
            #pragma vertex SurfaceVert
            #pragma fragment Frag

            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/SurfaceLitPass.hlsl"

            float4 Frag(Varyings i) : SV_Target
            {
                return SurfaceShade(i);
            }
            ENDHLSL
        }
    }
}

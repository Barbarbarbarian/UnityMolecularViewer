// Molecular Viewer — transparent atom impostors (X-ray / focus mode).
// Queue=Transparent, ZWrite Off: opaque geometry (the focused chain) renders
// first and writes depth, so shell fragments behind it are depth-culled —
// you get "solid payload wrapped in a fading shell" with no CPU sorting.
// Uniform per-chain alphas keep blending artifacts negligible.

Shader "MolecularViewer/AtomImpostorTransparent"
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
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent"
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            Cull Off
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ImpostorVert
            #pragma fragment Frag

            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/AtomImpostorPass.hlsl"

            float4 Frag(Varyings i) : SV_Target
            {
                return ImpostorShade(i);
            }
            ENDHLSL
        }
    }
}

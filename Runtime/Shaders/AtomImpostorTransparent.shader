// Molecular Viewer — transparent atom impostors (X-ray / focus mode).
// Queue=Transparent, ZWrite Off: opaque geometry (the focused chain) renders
// first and writes depth, so shell fragments behind it are depth-culled —
// you get "solid payload wrapped in a fading shell" with no CPU sorting. The
// test runs against the sphere's own surface depth, not its quad's: a shell
// atom peeking out from behind a solid one is not cut at the solid atom's
// centre plane.
// Uniform per-chain alphas keep blending artifacts negligible.
// The shell reads the scene's shadows like the opaque atoms do, but casts
// none: a faded chain that shaded the payload it reveals would defeat it.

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
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma vertex ImpostorVert
            #pragma fragment Frag

            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/AtomImpostorPass.hlsl"

            ImpostorOutput Frag(Varyings i)
            {
                ImpostorOutput o;
                o.color = ImpostorShade(i, o.depth);
                return o;
            }
            ENDHLSL
        }
    }
}

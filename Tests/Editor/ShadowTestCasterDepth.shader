// Molecular Viewer tests — the shipped ShadowCaster stage, writing the depth it computes
// into a colour target instead of the depth buffer. A depth buffer cannot be read back
// directly, so the caster tests draw through this pass to compare, texel by texel, the
// depth ImpostorShadowVert / ImpostorShadowDepth produce with the sphere's own. That the
// real pass then stores it as depth and shades pixels with it is what ImpostorShadowTests
// check, through the whole pipeline.

Shader "Hidden/MolecularViewerTests/ShadowCasterDepth"
{
    SubShader
    {
        Pass
        {
            Name "ShadowCasterDepth"

            // nothing is occluded and nothing is written to the depth buffer: every
            // fragment's value is wanted, including the ones the real pass would clamp
            ZTest Always
            ZWrite Off
            Cull Off
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma multi_compile _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma vertex ImpostorShadowVert
            #pragma fragment Frag

            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/AtomImpostorPass.hlsl"

            float4 Frag(ShadowVaryings i) : SV_Target
            {
                return float4(ImpostorShadowDepth(i), 0.0, 0.0, 1.0);
            }
            ENDHLSL
        }
    }
}

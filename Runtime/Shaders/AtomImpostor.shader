// Molecular Viewer — opaque atom impostors (spacefill, default).
// Forward pass with ZWrite On, writing the sphere's per-pixel depth (not the
// quad's), so overlapping atoms occlude each other exactly and act as proper
// occluders for depth-based effects; a DepthOnly pass with the same depth for
// renderers that prime it (SSAO from a depth prepass); and a ShadowCaster pass
// — that depth again, from the light — so the atoms shade each other and
// whatever lies behind them.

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
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma vertex ImpostorVert
            #pragma fragment Frag

            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/AtomImpostorPass.hlsl"

            ImpostorOutput Frag(Varyings i)
            {
                ImpostorOutput o;
                o.color = float4(ImpostorShade(i, o.depth).rgb, 1.0);
                return o;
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

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            Cull Off
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            // all stages, not only the vertex one as in URP's own casters: the atoms find
            // the light's direction per fragment, where the hit and its normal are known
            #pragma multi_compile _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma vertex ImpostorShadowVert
            #pragma fragment FragShadowDepth

            #include "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders/AtomImpostorPass.hlsl"

            float FragShadowDepth(ShadowVaryings i) : SV_Depth
            {
                return ImpostorShadowDepth(i);
            }
            ENDHLSL
        }
    }
}

// Molecular Viewer — URP Lit material configuration helpers.

using UnityEngine;
using UnityEngine.Rendering;

namespace MolecularViewer
{
    internal static class UrpMaterialUtil
    {
        /// <summary>Switch a URP Lit material between opaque and transparent surface
        /// types (the programmatic equivalent of the Inspector's Surface Type dropdown).</summary>
        public static void ConfigureLitSurface(Material m, Color color, float alpha, float smoothness = 0.45f)
        {
            if (alpha >= 0.999f)
            {
                m.SetFloat("_Surface", 0f);
                m.SetOverrideTag("RenderType", "Opaque");
                m.SetInt("_SrcBlend", (int)BlendMode.One);
                m.SetInt("_DstBlend", (int)BlendMode.Zero);
                m.SetInt("_ZWrite", 1);
                m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = -1; // shader default (Geometry)
                m.color = new Color(color.r, color.g, color.b, 1f);
            }
            else
            {
                m.SetFloat("_Surface", 1f);
                m.SetOverrideTag("RenderType", "Transparent");
                m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                m.SetInt("_ZWrite", 0);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)RenderQueue.Transparent;
                m.color = new Color(color.r, color.g, color.b, alpha);
            }
            m.SetFloat("_Smoothness", smoothness);
        }
    }
}

// Molecular Viewer — end-to-end GPU regression test for the atom impostor's quad
// sizing. One sphere is drawn through the opaque impostor shader — vertex expansion,
// rasterizer, fragment discard — and its lit pixels are compared with the analytic
// sphere test the fragment stage uses. (AtomImpostorQuad.hlsl itself, including how
// tight the quad is, is checked by ImpostorQuadBoundsTests.)

using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace MolecularViewer.Tests
{
    public class ImpostorSilhouetteTests
    {
        // ImpostorReference's frame: Width x Height, Fov, camera at the view-space origin
        const float Radius = 1f;
        const int Width = ImpostorReference.Width, Height = ImpostorReference.Height;
        const string OcclusionKeyword = "_SCREEN_SPACE_OCCLUSION";

        [Test]
        public void QuadCarriesTheWholeSilhouette()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("no graphics device — the impostor cannot be drawn here");

            // (case, view-space sphere center, near clip plane, whether the sphere is on
            // screen). A quad of half-size r only holds the silhouette from ~5 radii out, so
            // the close cases are the ones that went flat (worst on the side away from the
            // screen center). Nothing may be drawn from inside the sphere (every front hit
            // is behind the camera) or for a sphere beside or behind it.
            var cases = new (string name, Vector3 center, float near, bool visible)[]
            {
                ("far_on_axis", new Vector3(0f, 0f, -8f * Radius), 0.1f, true),
                ("two_radii_on_axis", new Vector3(0f, 0f, -2f * Radius), 0.1f, true),
                ("off_axis_lower_right", new Vector3(1.4f, -0.9f, -2.6f), 0.1f, true),
                ("off_axis_upper_left", new Vector3(-1.2f, 0.7f, -2.4f), 0.1f, true),
                ("center_nearer_than_near_plane", new Vector3(0.6f, 0f, -1.5f), 2f, true),
                ("camera_inside_sphere", new Vector3(0.3f, 0.2f, -0.5f), 0.1f, false),
                ("sphere_above_the_camera", new Vector3(0f, 5f, -0.5f), 0.1f, false),
                ("sphere_behind_the_camera", new Vector3(0f, 0f, 3f), 0.1f, false),
            };

            var failures = new List<string>();
            foreach (var (name, center, near, visible) in cases)
            {
                var proj = ImpostorReference.Projection(near);
                bool[] expected = ImpostorReference.HitMask(center, Radius, proj);
                bool[] actual = RenderSphere(center, near, proj);

                int area = 0, missing = 0, extra = 0;
                for (int i = 0; i < expected.Length; i++)
                {
                    if (expected[i]) area++;
                    if (expected[i] && !actual[i]) missing++;
                    else if (!expected[i] && actual[i]) extra++;
                }

                // a visible case whose reference silhouette covers (almost) nothing proves nothing
                if (visible && area < Width * Height / 400)
                    failures.Add($"{name}: the case is vacuous — the reference silhouette covers only {area} pixels");
                // pixel centers right on the silhouette may round differently on GPU and CPU
                int tolerance = Mathf.Max(16, area / 200);
                if (missing + extra > tolerance)
                    failures.Add($"{name}: {missing} silhouette pixels not drawn, {extra} drawn outside it "
                                 + $"(silhouette {area} px, tolerance {tolerance}); diff image {WriteDiff(name, actual, expected)}");
            }
            Assert.IsEmpty(failures, string.Join("\n", failures));
        }

        /// <summary>Which pixels one sphere lights up when drawn through the opaque
        /// impostor's forward pass for a camera at the view-space origin.</summary>
        static bool[] RenderSphere(Vector3 centerVS, float near, Matrix4x4 proj)
        {
            var shader = Shader.Find("MolecularViewer/AtomImpostor");
            Assert.IsNotNull(shader, "MolecularViewer/AtomImpostor not found — was the shader renamed?");

            var material = new Material(shader);
            var posRadius = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            var colors = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            var readback = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
            var cb = new CommandBuffer();
            // the scene's SSAO may have left the keyword on; with no occlusion texture of
            // our own the sphere would shade black
            bool occlusionOn = Shader.IsKeywordEnabled(OcclusionKeyword);
            Shader.DisableKeyword(OcclusionKeyword);
            Color32[] pixels;
            try
            {
                posRadius.SetData(new[] { new Vector4(centerVS.x, centerVS.y, centerVS.z, Radius) });
                colors.SetData(new[] { new Vector4(1f, 1f, 1f, 1f) });
                material.SetBuffer("_AtomPosRadius", posRadius);
                material.SetBuffer("_AtomColor", colors);

                // camera globals the way URP publishes them; view space is world space here
                Matrix4x4 gpuProj = GL.GetGPUProjectionMatrix(proj, true);
                cb.SetRenderTarget(rt);
                cb.ClearRenderTarget(true, true, Color.black);
                cb.SetGlobalMatrix("unity_MatrixV", Matrix4x4.identity);
                cb.SetGlobalMatrix("unity_MatrixInvV", Matrix4x4.identity);
                cb.SetGlobalMatrix("glstate_matrix_projection", gpuProj);
                cb.SetGlobalMatrix("unity_MatrixP", gpuProj);
                cb.SetGlobalMatrix("unity_MatrixVP", gpuProj);
                cb.SetGlobalVector("_WorldSpaceCameraPos", Vector3.zero);
                cb.SetGlobalVector("_ProjectionParams", new Vector4(1f, near, ImpostorReference.Far, 1f / near));
                cb.SetGlobalMatrix("_ObjectToWorld", Matrix4x4.identity);
                cb.SetGlobalFloat("_RadiusScale", 1f);
                cb.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 6, 1);
                Graphics.ExecuteCommandBuffer(cb);

                RenderTexture previous = RenderTexture.active;
                RenderTexture.active = rt;
                readback.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                RenderTexture.active = previous;
                pixels = readback.GetPixels32();
            }
            finally
            {
                if (occlusionOn) Shader.EnableKeyword(OcclusionKeyword);
                cb.Release();
                Object.DestroyImmediate(readback);
                rt.Release();
                Object.DestroyImmediate(rt);
                posRadius.Dispose();
                colors.Dispose();
                Object.DestroyImmediate(material);
            }

            // the ambient floor alone keeps every hit above black. No light data is set
            // up for a direct command-buffer draw, so stay well clear of it.
            var lit = new bool[pixels.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 p = pixels[i];
                lit[i] = p.r > 8 || p.g > 8 || p.b > 8;
            }
            return lit;
        }

        /// <summary>White where draw and reference agree on the silhouette, red where the
        /// draw missed it, cyan where it drew outside it.</summary>
        static string WriteDiff(string name, bool[] actual, bool[] expected)
        {
            var pixels = new Color32[actual.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = expected[i]
                    ? (actual[i] ? new Color32(255, 255, 255, 255) : new Color32(255, 0, 0, 255))
                    : (actual[i] ? new Color32(0, 255, 255, 255) : new Color32(0, 0, 0, 255));
            }
            var tex = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
            try
            {
                tex.SetPixels32(pixels);
                string path = Path.Combine(Application.temporaryCachePath, $"ImpostorSilhouette_{name}.png");
                File.WriteAllBytes(path, tex.EncodeToPNG());
                return path;
            }
            finally
            {
                Object.DestroyImmediate(tex);
            }
        }
    }
}

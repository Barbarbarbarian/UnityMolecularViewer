// Molecular Viewer — GPU regression test for the atom impostor's shadow caster. The
// shipped ShadowCaster stage runs for one sphere from a light's point of view —
// orthographic, the way URP renders a directional light's cascades; perspective, the way
// it renders spots and the faces of point lights — and the depth it computes for every
// texel is compared with the sphere's own: along parallel rays for a directional light,
// the ray/sphere wall facing the light for a punctual one. (Whether that then shades the
// right pixels — atlas, filtering, read-back — is the subject of ImpostorShadowTests.)

using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace MolecularViewer.Tests
{
    public class ImpostorShadowCasterTests
    {
        const int Tile = 160;   // one shadow slice's worth of texels
        const int Atlas = Tile * 2;
        const int ShadowCasterPass = 2;
        const float DepthTolerance = 1e-5f;
        const float RimDepthTolerance = 1e-2f; // depth shoots off towards the silhouette; a texel centre either side of it may round differently
        const int BoundarySlack = 16;          // texel centres the reference and the GPU may round to opposite sides of the silhouette

        [Test]
        public void DirectionalLightCasterStoresTheSphereDepth()
        {
            RequireGraphics();
            var light = LightView.Directional();

            // centre in light view space (the light looks down -Z), radius, tile origin in
            // the 2x2 atlas; the slice reaches from 1 to 20 units in front of the light.
            // The depth range first: a sphere wholly inside it, the wall facing the light
            // straddling the near plane, the same wall wholly in front of that plane (its
            // quad needs pinning to be drawn at all), and the wall straddling the far plane
            // (its quad lies behind it). Then laterally: on axis, off axis, half out of the
            // tile, and one wider than the tile.
            var cases = new (string name, Vector3 center, float radius, Vector2Int tile)[]
            {
                ("on_axis", new Vector3(0f, 0f, -8f), 1f, Vector2Int.zero),
                ("wall_straddling_the_near_plane", new Vector3(0.5f, 0.5f, -1.5f), 1f, new Vector2Int(0, Tile)),
                ("wall_in_front_of_the_near_plane", new Vector3(0.5f, 0.5f, -0.5f), 1f, new Vector2Int(Tile, 0)),
                ("wall_straddling_the_far_plane", new Vector3(0f, 0f, -20.5f), 1f, new Vector2Int(Tile, Tile)),
                ("off_axis", new Vector3(2.5f, -1.5f, -3f), 1f, new Vector2Int(Tile, 0)),
                ("half_out_of_the_tile", new Vector3(3.8f, 3.8f, -5f), 1f, Vector2Int.zero),
                ("wider_than_the_tile", new Vector3(0f, 0f, -10f), 6f, new Vector2Int(0, Tile)),
            };

            var failures = new List<string>();
            int onSphere = 0;
            foreach (var (name, center, radius, tile) in cases)
                onSphere += Compare(name, Cast(light, tile, center, radius), Reference(light, tile, center, radius), light, tile, failures);
            Assert.IsEmpty(failures, string.Join("\n", failures));
            Assert.That(onSphere, Is.GreaterThan(2000), "the sweep proved little: its cases put hardly a texel on a sphere");
        }

        [Test]
        public void PunctualLightCasterStoresTheSphereDepth()
        {
            RequireGraphics();
            var light = LightView.Spot();

            // the light sits at the view-space origin, its near plane 0.3 units out. Two
            // radii away the silhouette is much larger than a billboard of the sphere; a
            // wall nearer than the near plane, and a quad nearer still, must read as an
            // occluder for everything behind them; beside and behind the light nothing may
            // be written at all.
            var cases = new (string name, Vector3 center, float radius, Vector2Int tile)[]
            {
                ("on_axis_far", new Vector3(0f, 0f, -8f), 1f, Vector2Int.zero),
                ("close_on_axis", new Vector3(0f, 0f, -2.5f), 1f, new Vector2Int(Tile, 0)),
                ("close_off_axis", new Vector3(1.4f, -0.9f, -2.6f), 1f, new Vector2Int(0, Tile)),
                ("wider_than_the_frustum", new Vector3(0f, 0f, -1.2f), 1f, new Vector2Int(Tile, Tile)),
                ("wall_in_front_of_the_near_plane", new Vector3(0.3f, 0f, -1.1f), 1f, Vector2Int.zero),
                ("quad_in_front_of_the_near_plane", new Vector3(0f, 0f, -0.25f), 0.2f, new Vector2Int(Tile, 0)),
                ("light_inside_the_sphere", new Vector3(0.2f, 0.1f, -0.3f), 1f, new Vector2Int(0, Tile)),
                ("beside_the_light", new Vector3(0f, 5f, -0.5f), 1f, new Vector2Int(Tile, Tile)),
                ("behind_the_light", new Vector3(0f, 0f, 3f), 1f, Vector2Int.zero),
            };

            var failures = new List<string>();
            int onSphere = 0;
            foreach (var (name, center, radius, tile) in cases)
                onSphere += Compare(name, Cast(light, tile, center, radius), Reference(light, tile, center, radius), light, tile, failures);
            Assert.IsEmpty(failures, string.Join("\n", failures));
            Assert.That(onSphere, Is.GreaterThan(2000), "the sweep proved little: its cases put hardly a texel on a sphere");
        }

        /// <summary>URP moves its casters off their surface before recording them
        /// (ApplyShadowBias, with _ShadowBias both negative); atoms take the same push, so
        /// the Light Inspector's bias means the same for them.</summary>
        [Test]
        public void CasterTakesTheBiasTheWayUrpsCastersDo()
        {
            RequireGraphics();
            var bias = new Vector4(-0.15f, -0.3f, 0f, 0f);
            var center = new Vector3(1.5f, 0.5f, -6f);
            var tile = new Vector2Int(Tile, 0);
            var directional = LightView.Directional(towardLight: new Vector3(0.2f, 0.3f, 1f).normalized, bias: bias);
            var punctual = LightView.Spot(position: new Vector3(0.5f, -1f, -1f), bias: bias);

            var failures = new List<string>();
            Compare("directional", Cast(directional, tile, center, 1f), Reference(directional, tile, center, 1f), directional, tile, failures);
            Compare("punctual", Cast(punctual, tile, center, 1f), Reference(punctual, tile, center, 1f), punctual, tile, failures);
            Assert.IsEmpty(failures, string.Join("\n", failures));
        }

        static void RequireGraphics()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("no graphics device — nothing can be drawn here");
        }

        /// <summary>A light's view of the world: the projection URP renders its shadow slice
        /// with (CPU convention, the way the reference rays use it) and where the light is.</summary>
        struct LightView
        {
            public Matrix4x4 Projection;
            public float Near, Far;
            public bool Orthographic;
            public Vector4 Bias;        // what URP binds as _ShadowBias
            public Vector3 Direction;   // directional light: from the scene towards the light
            public Vector3 Position;    // punctual light: world position (a non-zero vector turns it punctual)

            public static LightView Directional(float halfSize = 4f, float near = 1f, float far = 20f,
                                                Vector3 towardLight = default, Vector4 bias = default)
                => new LightView { Projection = Matrix4x4.Ortho(-halfSize, halfSize, -halfSize, halfSize, near, far),
                                   Near = near, Far = far, Orthographic = true, Direction = towardLight, Bias = bias };

            public static LightView Spot(float fov = 90f, float near = 0.3f, float far = 20f,
                                         Vector3 position = default, Vector4 bias = default)
                => new LightView { Projection = Matrix4x4.Perspective(fov, 1f, near, far),
                                   Near = near, Far = far, Orthographic = false, Position = position, Bias = bias };

            public bool Punctual => Position != Vector3.zero;
            public Matrix4x4 GpuProjection => GL.GetGPUProjectionMatrix(Projection, true);
            public float NearDepth => DeviceDepth(GpuProjection * new Vector4(0f, 0f, -Near, 1f));
            public float FarDepth => DeviceDepth(GpuProjection * new Vector4(0f, 0f, -Far, 1f));

            /// <summary>View-space ray through pixel (x, y) of a slice: its origin and
            /// direction. Orthographic rays start on the quad's own depth, perspective ones
            /// at the light; both run down -Z.</summary>
            public void Ray(int x, int y, int size, out Vector3 origin, out Vector3 dir)
            {
                float nx = ((x + 0.5f) / size) * 2f - 1f, ny = ((y + 0.5f) / size) * 2f - 1f;
                dir = Orthographic ? Vector3.back : new Vector3(nx / Projection.m00, ny / Projection.m11, -1f).normalized;
                origin = Orthographic ? new Vector3(nx / Projection.m00, ny / Projection.m11, 0f) : Vector3.zero;
            }
        }

        static float DeviceDepth(Vector4 clip)
        {
            float ndc = clip.z / clip.w;
            return SystemInfo.usesReversedZBuffer ? ndc : ndc * 0.5f + 0.5f;
        }

        /// <summary>The depth the caster computes for every texel of the atlas, for one
        /// sphere drawn into one slice of it. It is written as colour through a pass that
        /// wraps the shipped ShadowCaster stage (ShadowTestCasterDepth.shader), because a
        /// depth buffer cannot be read back; the real pass is still checked to exist.</summary>
        static float[] Cast(LightView light, Vector2Int tile, Vector3 center, float radius)
        {
            var material = new Material(Shader.Find("Hidden/MolecularViewerTests/ShadowCasterDepth"));
            Assert.IsNotNull(material.shader, "Hidden/MolecularViewerTests/ShadowCasterDepth not found — a test shader went missing");
            var shipped = new Material(Shader.Find("MolecularViewer/AtomImpostor"));
            Assert.IsNotNull(shipped.shader, "MolecularViewer/AtomImpostor not found — was the shader renamed?");
            Assert.Less(ShadowCasterPass, shipped.passCount, "the opaque impostor lost a pass — ShadowCaster is no longer pass 2");
            Assert.AreEqual("ShadowCaster", shipped.GetPassName(ShadowCasterPass));
            UnityEngine.Object.DestroyImmediate(shipped);

            // URP switches casters to the punctual form with a global keyword
            const string punctualKeyword = "_CASTING_PUNCTUAL_LIGHT_SHADOW";
            bool keywordOn = Shader.IsKeywordEnabled(punctualKeyword);
            if (light.Punctual) Shader.EnableKeyword(punctualKeyword);
            else Shader.DisableKeyword(punctualKeyword);

            var posRadius = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            var colors = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            var atlas = new RenderTexture(Atlas, Atlas, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
            var cb = new CommandBuffer();
            float[] depth;
            try
            {
                posRadius.SetData(new[] { new Vector4(center.x, center.y, center.z, radius) });
                material.SetBuffer("_AtomPosRadius", posRadius);
                material.SetBuffer("_AtomColor", colors);

                Matrix4x4 view = Matrix4x4.identity, gpuProj = light.GpuProjection;
                cb.SetRenderTarget(atlas);
                // the atlas is cleared to the far plane, as a shadow map is
                cb.ClearRenderTarget(false, true, new Color(light.FarDepth, 0f, 0f, 0f));
                // URP renders each slice into its own tile of the atlas and binds the light's
                // matrices and placement for it (ShadowUtils.RenderShadowSlice)
                cb.SetViewport(new Rect(tile.x, tile.y, Tile, Tile));
                cb.SetGlobalMatrix("unity_MatrixV", view);
                cb.SetGlobalMatrix("unity_MatrixInvV", view.inverse);
                cb.SetGlobalMatrix("glstate_matrix_projection", gpuProj);
                cb.SetGlobalMatrix("unity_MatrixP", gpuProj);
                cb.SetGlobalMatrix("unity_MatrixVP", gpuProj * view);
                cb.SetGlobalMatrix("_ObjectToWorld", Matrix4x4.identity);
                cb.SetGlobalFloat("_RadiusScale", 1f);
                cb.SetGlobalVector("_ShadowBias", light.Bias);
                if (light.Punctual) cb.SetGlobalVector("_LightPosition", light.Position);
                else cb.SetGlobalVector("_LightDirection", light.Direction);
                cb.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 6, 1);
                cb.SetViewport(new Rect(0, 0, Atlas, Atlas));
                Graphics.ExecuteCommandBuffer(cb);

                var readback = new Texture2D(Atlas, Atlas, TextureFormat.RFloat, false, true);
                var previous = RenderTexture.active;
                RenderTexture.active = atlas;
                readback.ReadPixels(new Rect(0, 0, Atlas, Atlas), 0, 0);
                RenderTexture.active = previous;
                depth = readback.GetRawTextureData<float>().ToArray();
                UnityEngine.Object.DestroyImmediate(readback);
            }
            finally
            {
                if (keywordOn) Shader.EnableKeyword(punctualKeyword);
                else Shader.DisableKeyword(punctualKeyword);
                cb.Release();
                UnityEngine.Object.DestroyImmediate(atlas);
                posRadius.Dispose();
                colors.Dispose();
                UnityEngine.Object.DestroyImmediate(material);
            }
            return depth;
        }

        /// <summary>What the caster should compute for every texel of the slice: the
        /// sphere's depth where a ray hits it inside the slice's depth range; +Infinity
        /// where the hit is nearer than the near plane (it shadows everything behind it,
        /// so it has to read as the near plane itself); -Infinity where it lies beyond the
        /// far plane (it shades nothing in the slice, so it has to read as the far plane);
        /// zero where no ray hits the sphere.</summary>
        static float[] Reference(LightView light, Vector2Int tile, Vector3 center, float radius)
        {
            Matrix4x4 gpuProj = light.GpuProjection;
            float[] expected = new float[Atlas * Atlas];
            for (int y = 0; y < Tile; y++)
            for (int x = 0; x < Tile; x++)
            {
                light.Ray(x, y, Tile, out var origin, out var dir);

                // the fragment's own test: disc, then the wall facing the light (the far
                // wall with the light inside the sphere); parallel rays always hit in front
                Vector3 oc = center - origin;
                float b = Vector3.Dot(dir, oc), cc = oc.sqrMagnitude - radius * radius;
                float disc = b * b - cc;
                if (disc < 0f) continue;
                float root = Mathf.Sqrt(disc);
                float t = !light.Orthographic && cc < 0f ? b + root : b - root; // the far wall only where the light is a point inside the sphere
                if (!light.Orthographic && t <= 0f) continue;
                var hit = origin + dir * t;
                if (-hit.z < light.Near) { expected[(y + tile.y) * Atlas + x + tile.x] = float.PositiveInfinity; continue; }
                if (-hit.z > light.Far) { expected[(y + tile.y) * Atlas + x + tile.x] = float.NegativeInfinity; continue; }
                var normal = (hit - center) / radius;
                // URP's ApplyShadowBias: off the surface along the light's direction, in
                // along the normal, more so the flatter the light grazes it
                if (light.Bias != Vector4.zero)
                {
                    Vector3 towardLight = light.Punctual ? (light.Position - hit).normalized : light.Direction;
                    hit += towardLight * light.Bias.x + normal * ((1f - Mathf.Clamp01(Vector3.Dot(towardLight, normal))) * light.Bias.y);
                }
                expected[(y + tile.y) * Atlas + x + tile.x] = DeviceDepth(gpuProj * new Vector4(hit.x, hit.y, hit.z, 1f));
            }
            return expected;
        }

        /// <summary>Compares one draw with its reference. Returns how many texels the
        /// reference puts on the sphere — a run where that stays near zero proves nothing,
        /// so the tests sum it and insist on a real total.</summary>
        static int Compare(string name, float[] actual, float[] expected, LightView light, Vector2Int tile, List<string> failures)
        {
            float nearDepth = light.NearDepth, farDepth = light.FarDepth;
            bool InSlice(int x, int y) => x >= tile.x && y >= tile.y && x < tile.x + Tile && y < tile.y + Tile;
            bool OnSphere(int i) => i >= 0 && i < expected.Length && expected[i] != 0f; // a hit, in range or not

            int onSphere = 0, wrong = 0, leaked = 0;
            float worst = 0f;
            int worstX = 0, worstY = 0;
            for (int y = 0; y < Atlas; y++)
            for (int x = 0; x < Atlas; x++)
            {
                int i = y * Atlas + x;
                float want = InSlice(x, y) ? expected[i] : 0f;
                if (want == 0f)
                {
                    // no hit to record: the far plane, which is what the atlas was cleared to
                    if (Mathf.Abs(actual[i] - farDepth) > DepthTolerance) leaked++;
                    continue;
                }
                onSphere++;
                if (float.IsInfinity(want))
                {
                    // a wall outside the slice's depth range is recorded on the plane it crossed
                    if (Mathf.Abs(actual[i] - (want > 0f ? nearDepth : farDepth)) > DepthTolerance) wrong++;
                    continue;
                }
                // the depth shoots off towards the silhouette: there a texel centre the
                // reference and the GPU place on opposite sides of it is not an error
                bool rim = !OnSphere(i - Atlas) || !OnSphere(i + Atlas) || !OnSphere(i - 1) || !OnSphere(i + 1);
                float error = Mathf.Abs(actual[i] - want);
                bool off = rim ? error > RimDepthTolerance && Mathf.Abs(actual[i] - farDepth) > DepthTolerance
                               : error > DepthTolerance;
                if (!off) continue;
                if (error > worst) { worst = error; worstX = x; worstY = y; }
                wrong++;
            }

            if (wrong > BoundarySlack || leaked > BoundarySlack)
                failures.Add($"{name}: {wrong} of {onSphere} texels carry the wrong depth, {leaked} written where no ray hits "
                           + $"(worst error {worst:E2} at texel {worstX},{worstY}; the atlas is cleared to {farDepth})");
            return onSphere;
        }
    }
}

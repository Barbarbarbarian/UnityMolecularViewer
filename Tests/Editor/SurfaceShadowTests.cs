// Molecular Viewer — end-to-end GPU regression tests for the molecular surface's shadows,
// the counterpart of ImpostorShadowTests: the surface shaders on real meshes in the shared
// test scene, next to ordinary Lit geometry, under a light that casts. Each test states,
// from the geometry alone — analytic for a sphere, ray casts against the mesh for a built
// molecular surface — which pixels must be shaded and which must be lit, and the rendered
// image has to agree: that covers the ShadowCaster pass into the cascade map and the
// forward pass reading it back, and that the surface does not shade itself where nothing
// stands in front of it.

using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using static MolecularViewer.Tests.ShadowTestImage;
using static MolecularViewer.Tests.ShadowTestScene;

namespace MolecularViewer.Tests
{
    public class SurfaceShadowTests
    {
        const string SurfaceShader = "MolecularViewer/SurfaceLit";
        const string TransparentSurfaceShader = "MolecularViewer/SurfaceLitTransparent";

        [Test]
        public void TheSurfaceCastsShadowsOntoOtherObjects()
        {
            RequireGraphics();
            using (var scene = new ShadowTestScene(LightShadows.Hard, cascades: 1))
            {
                scene.AddPlane(); // z = 0, facing the camera
                var center = new Vector3(-1.5f, -1f, -4f);
                scene.AddSurface(UnitSphere(), SurfaceShader, center, Quaternion.identity, scale: 2f, ShadowCastingMode.On);
                Color[] image = scene.Render();

                // the shadow of a sphere under a directional light is its silhouette seen
                // along the light: a point of the plane is shaded when the light ray through
                // it passes within r of the centre
                int shaded = 0, lit = 0;
                var failures = new List<string>();
                ForEachPixel((x, y, q) =>
                {
                    if (OverlapsSphere(q, center, 1f)) return; // the sphere itself
                    float clearance = RayClearance(q, center, KeyDirection) - 1f;
                    float level = Luminance(image[y * Width + x]);
                    // three pixels in from the boundary, either side
                    if (clearance < -Pixel * 3f)
                    {
                        shaded++;
                        if (level > 0.1f) failures.Add($"plane pixel ({x}, {y}) inside the shadow is lit: {level:F3}");
                    }
                    else if (clearance > Pixel * 3f)
                    {
                        lit++;
                        if (level < 0.2f) failures.Add($"plane pixel ({x}, {y}) outside the shadow is shaded: {level:F3}");
                    }
                });

                WriteImage("cast_onto_plane", image);
                Assert.That(shaded, Is.GreaterThan(200), "the case is vacuous: no plane pixel lies in the shadow");
                Assert.That(lit, Is.GreaterThan(2000), "the case is vacuous: almost no plane pixel is lit");
                Assert.IsEmpty(failures.Take(10), string.Join("\n", failures.Take(10)));
            }
        }

        /// <summary>Both surface shaders: the opaque one, and the transparent one a faded
        /// surface uses — it casts nothing, but takes the shadows of what does.</summary>
        [Test]
        public void TheSurfaceReceivesShadowsFromOtherObjects()
        {
            RequireGraphics();
            foreach (var (kind, shader, alpha) in new[] { ("opaque", SurfaceShader, 1f), ("transparent", TransparentSurfaceShader, 0.6f) })
            {
                using (var scene = new ShadowTestScene(LightShadows.Hard, cascades: 1))
                {
                    var center = new Vector3(0f, 0f, -3f);
                    scene.AddSurface(UnitSphere(), shader, center, Quaternion.identity, scale: 2f, ShadowCastingMode.On, alpha);
                    Color[] unshaded = scene.Render();

                    // a slab well up the light, down and to the left of the sphere in the image: it
                    // stays out of the sphere's own silhouette, so the camera sees the shadow it
                    // throws on the sphere's lit side instead of the slab in front of it
                    var slabCenter = new Vector3(-1.9f, -1.9f, -9.4f);
                    var slabSize = new Vector3(1.2f, 1.2f, 0.4f);
                    scene.AddBox(slabCenter, slabSize);
                    Color[] shaded = scene.Render();

                    var verdict = CompareShade(unshaded, shaded, (x, y) =>
                    {
                        if (!OnTheSphereMesh(x, y, center, 1f, out var p, out var n)) return 0;
                        if (BlockedByBox(p, Vector3.back, slabCenter, slabSize)) return 0; // the slab is drawn over it
                        // near the terminator the key light contributes little: nothing to measure
                        return Vector3.Dot(n, -KeyDirection) < 0.3f ? 0
                            : BlockedByBox(p, KeyDirection, slabCenter, slabSize) ? 1 : -1;
                    });

                    WriteImage($"receive_{kind}_before", unshaded);
                    WriteImage($"receive_{kind}_after", shaded);
                    Assert.That(verdict.expected, Is.GreaterThan(100), $"{kind} surface: the case is vacuous: the slab shades almost nothing");
                    Assert.IsEmpty(verdict.missed, $"{kind} surface: pixels behind the slab are lit:\n" + string.Join("\n", verdict.missed.Take(10)));
                    Assert.IsEmpty(verdict.invented, $"{kind} surface: pixels the slab does not cover went dark:\n" + string.Join("\n", verdict.invented.Take(10)));
                }
            }
        }

        /// <summary>A lone sphere is convex: nothing of it can be in its own shadow. This is
        /// the acne regression for the surface, read through URP's own lookup — a shadow map's
        /// texels are wide next to a sphere's curvature, so a surface recorded or read back
        /// with too little bias shades its own lit side. Hard shadows; soft ones at each
        /// filter width (4 taps, 5x5, 7x7 — the wide ones reach texels far from the lit
        /// point); and a sphere shrunk in the farthest of four cascades, where the curvature
        /// within a texel is at its worst.</summary>
        [Test]
        public void ALoneSurfaceIsNotShadedByItself()
        {
            RequireGraphics();
            var failures = new List<string>();
            int compared = 0;
            foreach (var (shadows, cascades, radius, quality) in new[]
                     {
                         (LightShadows.Hard, 1, 1f, 1), (LightShadows.Soft, 1, 1f, 1), (LightShadows.Soft, 1, 1f, 2),
                         (LightShadows.Soft, 1, 1f, 3), (LightShadows.Hard, 4, 0.35f, 1), (LightShadows.Soft, 4, 0.35f, 2)
                     })
            {
                string name = $"{shadows}, {cascades} cascades, radius {radius:0.00}, soft quality {quality}";
                using (var scene = new ShadowTestScene(shadows, cascades, quality))
                {
                    var center = new Vector3(0f, 0f, -3f);
                    scene.AddSurface(UnitSphere(), SurfaceShader, center, Quaternion.identity, scale: 2f * radius, ShadowCastingMode.On);
                    Color[] casting = scene.Render();

                    // same sphere, same light, with the scene's shadows simply switched off
                    scene.KeyShadows = LightShadows.None;
                    Color[] unshadowed = scene.Render();

                    int caseCompared = 0;
                    ForEachPixel((x, y, _) =>
                    {
                        // the whole visible disc, terminator and all: the key light's wrapped
                        // floor is still its light, so a shadow shows wherever it falls
                        if (!OnTheSphereMesh(x, y, center, radius, out _, out _)) return;
                        int i = y * Width + x;
                        caseCompared++;
                        float ratio = Luminance(casting[i]) / Mathf.Max(Luminance(unshadowed[i]), 1e-4f);
                        if (ratio < 0.97f)
                            failures.Add($"({name}) pixel ({x}, {y}): {ratio:P0} of the unshadowed light, " +
                                         $"{Luminance(casting[i]):F3} against {Luminance(unshadowed[i]):F3}");
                    });

                    WriteImage($"acne_{shadows}_{cascades}_r{radius:0.00}_q{quality}_casting", casting);
                    WriteImage($"acne_{shadows}_{cascades}_r{radius:0.00}_q{quality}_unshadowed", unshadowed);
                    Assert.That(caseCompared, Is.GreaterThan(20), $"({name}) the case is vacuous: too few pixels on the lit side");
                    compared += caseCompared;
                }
            }
            Assert.That(compared, Is.GreaterThan(500), "the case is vacuous: too few pixels on the lit side");
            Assert.IsEmpty(failures, "a lone surface shades its own lit side:\n" + string.Join("\n", failures.Take(10)));
        }

        /// <summary>What the molecular surface is: bumps the size of atoms, fused, with a
        /// block in front of a plate. Only what stands between a lit point and the light may
        /// shade it — the block's shadow across the plate must show, and wherever the way to
        /// the light is clear the surface must keep its light. Read back without enough bias,
        /// the bumps shade their own lit sides: acne over the whole plate, not only in the
        /// shadow. The shadow map is 512 wide, which makes a bump about seven texels across —
        /// what the atoms of a molecule have in the far cascades of a wide scene.</summary>
        [Test]
        public void TheSurfaceShadesItselfOnlyWhereSomethingStandsInFront()
        {
            RequireGraphics();
            // two texels of the map are close to four pixels here, and the wide soft filters reach two texels
            const int coarseMapMargin = 7;
            Mesh surface = BuildLobedSurface();
            try
            {
                foreach (var (shadows, cascades, quality) in new[]
                         {
                             (LightShadows.Hard, 1, 1), (LightShadows.Soft, 1, 2),
                             (LightShadows.Hard, 4, 1), (LightShadows.Soft, 4, 2)
                         })
                {
                    string name = $"{shadows}, {cascades} cascades, soft quality {quality}";
                    using (var scene = new ShadowTestScene(shadows, cascades, quality, shadowResolution: 512))
                    {
                        var center = new Vector3(0f, 0f, -3f);
                        var renderer = scene.AddSurface(surface, SurfaceShader, center, Quaternion.identity, scale: 1f, ShadowCastingMode.On);
                        var collider = renderer.gameObject.AddComponent<MeshCollider>();
                        collider.sharedMesh = surface;
                        Physics.SyncTransforms();
                        Color[] casting = scene.Render();

                        scene.KeyShadows = LightShadows.None; // same surface, same light, no shadows
                        Color[] unshadowed = scene.Render();

                        var verdict = Verdicts(scene, collider);
                        var result = CompareShade(unshadowed, casting, (x, y) => verdict[y * Width + x], coarseMapMargin);
                        // the stricter side of the same question: a lit pixel keeps its light whole
                        var lit = LitPixelsThatLostLight(unshadowed, casting, verdict, coarseMapMargin);

                        WriteImage($"lobes_{shadows}_{cascades}_q{quality}_casting", casting);
                        WriteImage($"lobes_{shadows}_{cascades}_q{quality}_unshadowed", unshadowed);
                        Assert.That(result.expected, Is.GreaterThan(30), $"({name}) the case is vacuous: the block's shadow covers hardly a settled pixel");
                        Assert.That(lit.compared, Is.GreaterThan(100), $"({name}) the case is vacuous: hardly a settled pixel is lit");
                        Assert.IsEmpty(result.missed, $"({name}) surface pixels behind the block are lit:\n" + string.Join("\n", result.missed.Take(10)));
                        Assert.IsEmpty(result.invented, $"({name}) surface pixels the way to the light is clear of went dark:\n" + string.Join("\n", result.invented.Take(10)));
                        Assert.IsEmpty(lit.lost, $"({name}) lit surface pixels lost light with nothing in front of them:\n" + string.Join("\n", lit.lost.Take(10)));
                    }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(surface);
            }
        }

        /// <summary>The engine's own sphere mesh, one unit across — an asset, not this test's
        /// to destroy.</summary>
        static Mesh UnitSphere()
        {
            var temporary = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh mesh = temporary.GetComponent<MeshFilter>().sharedMesh;
            UnityEngine.Object.DestroyImmediate(temporary);
            return mesh;
        }

        /// <summary>The sphere's front surface point under image pixel (x, y), as long as the
        /// pixel lies safely inside the disc: the sphere mesh is a polygon, and its silhouette
        /// sits a little inside the sphere's circle.</summary>
        static bool OnTheSphereMesh(int x, int y, Vector3 center, float radius, out Vector3 p, out Vector3 n)
        {
            p = Vector3.zero; n = Vector3.zero;
            var q = PlanePoint(x, y);
            if (new Vector2(q.x - center.x, q.y - center.y).magnitude > radius - 2f * Pixel) return false;
            return SphereSurface(x, y, center, radius, out p, out n);
        }

        /// <summary>For every pixel the test camera draws of <paramref name="collider"/>: 1
        /// where its way to the key light is blocked well past its own surface by the
        /// collider itself, -1 where the way is clear, and 0 where little of the key light
        /// arrives anyway (the terminator), where something stands in the way only right at
        /// the surface (a sliver no map resolves), and wherever the pixel is not on it.</summary>
        static int[] Verdicts(ShadowTestScene scene, Collider collider)
        {
            const float OffTheFace = 0.01f;     // where the ray to the light starts
            const float PastTheSlivers = 0.12f; // closer than this, an obstacle is a crease of the surface itself

            var verdict = new int[Width * Height];
            int mask = 1 << scene.Layer;
            Vector3 toLight = -KeyDirection;
            ForEachPixel((x, y, q) =>
            {
                if (!Physics.Raycast(new Vector3(q.x, q.y, CameraZ), Vector3.forward, out var hit, 50f, mask)) return;
                if (Vector3.Dot(hit.normal, toLight) < 0.3f) return;
                if (Physics.Raycast(hit.point + hit.normal * OffTheFace, toLight, out var obstacle, 50f, mask))
                    verdict[y * Width + x] = obstacle.distance > PastTheSlivers ? 1 : 0;
                else
                    verdict[y * Width + x] = -1;
            });
            return verdict;
        }

        /// <summary>The surface of two blocks of atoms: a plate eleven atoms by eleven, two
        /// deep, and a block of four by four by four well in front of it, down and to the
        /// left — far enough that the block's shadow lands on the plate's lit face clear of
        /// the block itself, over the bumps. Scaled so that a block's face is about a unit
        /// and a half across.</summary>
        static Mesh BuildLobedSurface()
        {
            var text = new StringBuilder();
            int serial = 1;
            AddLattice(text, new Vector3(-12.5f, -12.5f, 40f), new Vector3Int(11, 11, 2), ref serial);
            AddLattice(text, new Vector3(-12.5f, -12.5f, 0f), new Vector3Int(4, 4, 4), ref serial);
            var pdb = PdbStructureTests.ParseText(text.ToString());
            return MolecularSurfaceBuilder.CreateMesh(
                MolecularSurfaceBuilder.Build(pdb, 0.16f, new SurfaceBuildParams { CellSize = 0.5f }), "SurfaceShadowLobes");
        }

        /// <summary>Atoms on a lattice 2.5 Å apart, in Ångströms, each nudged off its site and
        /// alternate ones oxygen (smaller than carbon): bumps of unequal height, as on a real
        /// surface, instead of a regular grid of grooves.</summary>
        static void AddLattice(StringBuilder text, Vector3 first, Vector3Int count, ref int serial)
        {
            for (int x = 0; x < count.x; x++)
                for (int y = 0; y < count.y; y++)
                    for (int z = 0; z < count.z; z++)
                    {
                        // deterministic, different on every axis: 0.37, 0.61, 0.83 of the way from -0.7 to +0.7
                        var jitter = new Vector3(Nudge(serial * 3, 0.37f), Nudge(serial * 3 + 1, 0.61f), Nudge(serial * 3 + 2, 0.83f));
                        string element = (x + y + z) % 2 == 0 ? " C" : " O";
                        text.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial, " CA ", "GLY", 'A', 1,
                            first + new Vector3(x, y, z) * 2.5f + jitter, element));
                        serial++;
                    }
        }

        /// <summary>A repeatable pseudo-random offset within ±0.7 Å, from the fractional part
        /// of an irrational multiple of the seed.</summary>
        static float Nudge(int seed, float stride)
        {
            float fraction = (seed * stride * 7.13f) % 1f;
            return Mathf.Lerp(-0.7f, 0.7f, fraction < 0f ? fraction + 1f : fraction);
        }

        static void WriteImage(string name, Color[] linear) => ShadowTestImage.WriteImage(name, linear, "SurfaceShadow");
    }
}

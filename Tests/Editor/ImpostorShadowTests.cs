// Molecular Viewer — end-to-end GPU regression tests for the atom impostor's shadows.
// Atoms are drawn through the real shader with the real draw call (Graphics.RenderPrimitives,
// shadow casting on) into a real URP camera, next to ordinary Lit geometry, with a light
// that casts. Each test states, from the geometry alone, which pixels must be shaded and
// which must be lit, and the rendered image has to agree — which covers the whole path:
// the ShadowCaster pass into the cascade map, the forward pass reading it back.

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using static MolecularViewer.Tests.ShadowTestImage;
using static MolecularViewer.Tests.ShadowTestScene;

namespace MolecularViewer.Tests
{
    public class ImpostorShadowTests
    {
        [Test]
        public void AtomsCastShadowsOntoOtherObjects()
        {
            RequireGraphics();
            using (var scene = new ShadowTestScene(LightShadows.Hard, cascades: 1))
            {
                scene.AddPlane(); // z = 0, facing the camera
                var center = new Vector3(-1.5f, -1f, -4f);
                scene.AddAtoms((center, 1f));
                Color[] image = scene.Render();

                // the shadow of a sphere under a directional light is its silhouette seen
                // along the light: a point of the plane is shaded when the light ray through
                // it passes within r of the centre
                int shaded = 0, lit = 0;
                var failures = new List<string>();
                ShadowTestScene.ForEachPixel((x, y, q) =>
                {
                    if (ShadowTestScene.OverlapsSphere(q, center, 1f)) return; // the atom itself
                    float clearance = ShadowTestScene.RayClearance(q, center, KeyDirection) - 1f;
                    float level = Luminance(image[y * ShadowTestScene.Width + x]);
                    // three pixels in from the boundary, either side
                    if (clearance < -ShadowTestScene.Pixel * 3f)
                    {
                        shaded++;
                        if (level > 0.1f) failures.Add($"plane pixel ({x}, {y}) inside the shadow is lit: {level:F3}");
                    }
                    else if (clearance > ShadowTestScene.Pixel * 3f)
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

        /// <summary>The premise of every expectation in this file: under the test camera an
        /// atom covers exactly the disc of its sphere. An impostor that casts perspective
        /// rays through an orthographic projection — the sizing in AtomImpostorQuad.hlsl is
        /// written for a camera that is a point — draws the sphere larger than it is, by a
        /// sixth of its radius with the camera three radii away, which is where this atom is
        /// put: near enough that the difference is more than a pixel.</summary>
        [Test]
        public void AnAtomCoversExactlyItsSilhouette()
        {
            RequireGraphics();
            using (var scene = new ShadowTestScene(LightShadows.None, cascades: 1))
            {
                var center = new Vector3(0f, 0f, -9f);
                scene.AddAtoms((center, 1f));
                Color[] image = scene.Render();

                int inside = 0, outside = 0;
                var failures = new List<string>();
                ShadowTestScene.ForEachPixel((x, y, q) =>
                {
                    // a whole pixel on one side of the silhouette, another half for the
                    // rasterizer's own rule of where a pixel is
                    float distance = Vector2.Distance(new Vector2(q.x, q.y), new Vector2(center.x, center.y));
                    float level = Luminance(image[y * ShadowTestScene.Width + x]);
                    if (distance < 1f - ShadowTestScene.Pixel)
                    {
                        inside++;
                        if (level < 0.01f) failures.Add($"pixel ({x}, {y}) inside the silhouette is not drawn");
                    }
                    else if (distance > 1f + ShadowTestScene.Pixel)
                    {
                        outside++;
                        if (level > 0f) failures.Add($"pixel ({x}, {y}) outside the silhouette is drawn: {level:F3}");
                    }
                });

                WriteImage("silhouette", image);
                // the disc holds some 1900 pixels at this size
                Assert.That(inside, Is.GreaterThan(1500), "the case is vacuous: hardly a pixel lies inside the silhouette");
                Assert.That(outside, Is.GreaterThan(2000), "the case is vacuous: hardly a pixel lies outside it");
                Assert.IsEmpty(failures.Take(10), string.Join("\n", failures.Take(10)));
            }
        }

        [Test]
        public void AtomsReceiveShadowsFromOtherObjects()
        {
            RequireGraphics();
            using (var scene = new ShadowTestScene(LightShadows.Hard, cascades: 1))
            {
                var center = new Vector3(0f, 0f, -3f);
                scene.AddAtoms((center, 1f));
                Color[] unshaded = scene.Render();

                // a slab well up the light, down and to the left of the atom in the image: it
                // stays out of the atom's own silhouette, so the camera sees the shadow it
                // throws on the atom's lit side instead of the slab in front of it
                var slabCenter = new Vector3(-1.9f, -1.9f, -9.4f);
                var slabSize = new Vector3(1.2f, 1.2f, 0.4f);
                scene.AddBox(slabCenter, slabSize);
                Color[] shaded = scene.Render();

                var verdict = CompareShade(unshaded, shaded, (x, y) =>
                {
                    if (!SphereSurface(x, y, center, 1f, out var p, out var n)) return 0;
                    if (ShadowTestScene.BlockedByBox(p, Vector3.back, slabCenter, slabSize)) return 0; // the slab is drawn over it
                    // near the terminator the key light contributes little: nothing to measure
                    return Vector3.Dot(n, -KeyDirection) < 0.3f ? 0
                        : ShadowTestScene.BlockedByBox(p, KeyDirection, slabCenter, slabSize) ? 1 : -1;
                });

                WriteImage("receive_before", unshaded);
                WriteImage("receive_after", shaded);
                Assert.That(verdict.expected, Is.GreaterThan(100), "the case is vacuous: the slab shades almost nothing");
                Assert.IsEmpty(verdict.missed, "atom pixels behind the slab are lit:\n" + string.Join("\n", verdict.missed.Take(10)));
                Assert.IsEmpty(verdict.invented, "atom pixels the slab does not cover went dark:\n" + string.Join("\n", verdict.invented.Take(10)));
            }
        }

        [Test]
        public void AtomsShadeEachOther()
        {
            RequireGraphics();
            foreach (int cascades in new[] { 1, 4 })
            {
                using (var scene = new ShadowTestScene(LightShadows.Hard, cascades))
                {
                    var target = new Vector3(0.5f, -0.5f, -2.5f);
                    // the occluder sits up the light, off the axis: its shadow crosses the
                    // target's lit side as a crescent rather than covering it whole
                    var occluder = target - KeyDirection * 3f + new Vector3(0.35f, -0.2f, 0f);
                    scene.AddAtoms((target, 1f), (occluder, 0.8f));
                    Color[] both = scene.Render();

                    using (var alone = new ShadowTestScene(LightShadows.Hard, cascades))
                    {
                        alone.AddAtoms((target, 1f));
                        Color[] unshaded = alone.Render();

                        var verdict = CompareShade(unshaded, both, (x, y) =>
                        {
                            if (!SphereSurface(x, y, target, 1f, out var p, out var n)) return 0;
                            // drawn in front of the target: its own pixels, not the target's
                            if (ShadowTestScene.OverlapsSphere(p, occluder, 0.8f)) return 0;
                            return Vector3.Dot(n, -KeyDirection) < 0.3f ? 0
                                : ShadowTestScene.RayClearance(p, occluder, KeyDirection) < 0.8f ? 1 : -1;
                        });

                        WriteImage($"self_shadow_{cascades}_cascades_before", unshaded);
                        WriteImage($"self_shadow_{cascades}_cascades_after", both);
                        Assert.That(verdict.expected, Is.GreaterThan(100), $"({cascades} cascades) the case is vacuous: the occluder shades almost nothing");
                        Assert.IsEmpty(verdict.missed, $"({cascades} cascades) atom pixels in another atom's shadow are lit:\n" + string.Join("\n", verdict.missed.Take(10)));
                        Assert.IsEmpty(verdict.invented, $"({cascades} cascades) atom pixels no atom covers went dark:\n" + string.Join("\n", verdict.invented.Take(10)));
                    }
                }
            }
        }

        /// <summary>A lone sphere is convex: nothing of it can be in its own shadow. This is
        /// the acne regression — a shadow map's texels are wide next to an atom's curvature,
        /// so a caster recorded or read back naively shades its own lit side. Hard shadows;
        /// soft ones at each filter width (4 taps, 5x5, 7x7 — the wide ones reach texels far
        /// from the lit point); and an atom shrunk to a few texels of the map in the farthest
        /// of four cascades — the size atoms really have in a scene, where the curvature
        /// within a texel is at its worst.</summary>
        [Test]
        public void ALoneAtomIsNotShadedByItself()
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
                    scene.AddAtoms((center, radius));
                    Color[] casting = scene.Render();

                    // same atom, same light, with the scene's shadows simply switched off
                    scene.KeyShadows = LightShadows.None;
                    Color[] unshadowed = scene.Render();

                    int caseCompared = 0;
                    ShadowTestScene.ForEachPixel((x, y, _) =>
                    {
                        // the whole visible disc, terminator and all: the key light's wrapped
                        // floor is still its light, so a shadow shows wherever it falls
                        if (!SphereSurface(x, y, center, radius, out _, out _)) return;
                        int i = y * ShadowTestScene.Width + x;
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
            Assert.IsEmpty(failures, "a lone atom shades its own lit side:\n" + string.Join("\n", failures.Take(10)));
        }

        /// <summary>Only what stands between a lit point and the light may shade it. The
        /// neighbour here pokes out in front of the atom's steep side near its limb — in
        /// front of the surface there, behind every lit point that gets more than a third
        /// of the light — so it must leave that lit surface exactly as it was. (It shows
        /// on the terminator alone, where it does stand in front.) Read the wrong way —
        /// against the atom's wall, or the neighbour's own surface drawn where the atom's
        /// should be — this comes out as a thin dark band a few texels inside the limb,
        /// wherever atoms touch.</summary>
        /// <summary>Where two atoms overlap on screen, the nearer surface is the one drawn
        /// — not the atom whose centre is nearer, which is what the quad's own depth would
        /// decide. The neighbour here is a small atom on the big one's limb with its centre
        /// a little nearer the camera: most of the overlap is truly its, but along the
        /// overlap's inner edge the big atom's surface still stands in front of it.</summary>
        [Test]
        public void TheNearerSurfaceIsDrawnWhereAtomsOverlap()
        {
            RequireGraphics();
            var atom = new Vector3(0f, 0f, -3f);
            var neighbour = atom - KeyDirection * 0.05f + new Vector3(0.8f, -0.6f, 0f) * 1.03f;
            using (var scene = new ShadowTestScene(LightShadows.None, cascades: 1))
            {
                scene.AddAtoms((atom, 1f));
                Color[] alone = scene.Render();
                scene.AddAtoms((neighbour, 0.25f)); // drawn after the atom, so only depth can keep it back
                Color[] both = scene.Render();

                int atomInFront = 0, neighbourInFront = 0;
                var failures = new List<string>();
                ShadowTestScene.ForEachPixel((x, y, q) =>
                {
                    if (!SphereSurface(x, y, atom, 1f, out var p, out _)) return;
                    if (!ShadowTestScene.OverlapsSphere(q, neighbour, 0.25f)) return; // outside the overlap
                    int i = y * ShadowTestScene.Width + x;
                    if (Covers(q, p, neighbour, 0.25f))
                    {
                        neighbourInFront++;
                        return;
                    }
                    atomInFront++;
                    float ratio = Luminance(both[i]) / Mathf.Max(Luminance(alone[i]), 1e-4f);
                    if (Mathf.Abs(ratio - 1f) > 0.03f)
                        failures.Add($"pixel ({x}, {y}): the atom's surface is in front, but it changed by {ratio:F2} with the neighbour added");
                });

                Assert.That(atomInFront, Is.GreaterThan(5), "the case is vacuous: hardly a pixel of the overlap has the atom in front");
                Assert.That(neighbourInFront, Is.GreaterThan(5), "the case is vacuous: hardly a pixel of the overlap has the neighbour in front");
                Assert.IsEmpty(failures, string.Join("\n", failures.Take(10)));
            }
        }

        [Test]
        public void ANeighbourBehindTheLitSurfaceDoesNotShadeIt()
        {
            RequireGraphics();
            foreach (int quality in new[] { 2, 3 }) // the wide filters reach the texels that carry the neighbour
            {
                var target = new Vector3(0f, 0f, -3f);
                // Across the light's view of the atom: e is perpendicular to the key light and to the
                // view axis, so the lit surface all along it faces the camera. The neighbour's centre
                // sits just past the limb and a twentieth of a unit nearer the light than the atom's
                // centre plane: in front of the atom's steep side under the limb, behind every lit
                // point that gets more than a third of the light.
                var e = new Vector3(0.8f, -0.6f, 0f);
                var neighbour = target - KeyDirection * 0.05f + e * 1.03f;
                using (var scene = new ShadowTestScene(LightShadows.Soft, cascades: 1, quality))
                {
                    scene.AddAtoms((target, 1f), (neighbour, 0.25f));
                    Color[] both = scene.Render();

                    using (var alone = new ShadowTestScene(LightShadows.Soft, cascades: 1, quality))
                    {
                        alone.AddAtoms((target, 1f));
                        Color[] unshaded = alone.Render();

                        int compared = 0;
                        var failures = new List<string>();
                        ShadowTestScene.ForEachPixel((x, y, q) =>
                        {
                            if (!SphereSurface(x, y, target, 1f, out var p, out var n)) return;
                            if (Vector3.Dot(n, -KeyDirection) < 0.35f) return; // this is about the lit surface
                            if (Covers(q, p, neighbour, 0.25f)) return;        // the neighbour is drawn over it
                            int i = y * ShadowTestScene.Width + x;
                            compared++;
                            float ratio = Luminance(both[i]) / Mathf.Max(Luminance(unshaded[i]), 1e-4f);
                            if (ratio < 0.97f)
                                failures.Add($"(soft quality {quality}) pixel ({x}, {y}): {ratio:P0} of the light without the " +
                                             $"neighbour, {Luminance(both[i]):F3} against {Luminance(unshaded[i]):F3}");
                        });

                        WriteImage($"neighbour_q{quality}_alone", unshaded);
                        WriteImage($"neighbour_q{quality}_both", both);
                        Assert.That(compared, Is.GreaterThan(300), $"(soft quality {quality}) the case is vacuous: too few lit pixels");
                        Assert.IsEmpty(failures, "a neighbour behind the lit surface shades it:\n" + string.Join("\n", failures.Take(10)));
                    }
                }
            }
        }

        /// <summary>Whether the sphere (<paramref name="center"/>, <paramref name="radius"/>)
        /// is drawn in front of the atom's surface point <paramref name="p"/> that the test
        /// camera sees at image position <paramref name="q"/> — both under the orthographic
        /// look down +Z, so the nearer front wins.</summary>
        static bool Covers(Vector3 q, Vector3 p, Vector3 center, float radius)
        {
            float dx = q.x - center.x, dy = q.y - center.y;
            float depth = radius * radius - dx * dx - dy * dy;
            return depth > 0f && center.z - Mathf.Sqrt(depth) < p.z;
        }
    }
}

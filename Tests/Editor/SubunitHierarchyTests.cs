// Molecular Viewer — EditMode tests for the subunit GameObject hierarchy.

using NUnit.Framework;
using UnityEngine;

namespace MolecularViewer.Tests
{
    public class DisplayNameTests
    {
        [Test]
        public void SubunitKeywordIsExtracted()
        {
            var chain = new PdbChain { Id = 'A', SubunitName = "ATP SYNTHASE SUBUNIT ALPHA, MITOCHONDRIAL" };
            Assert.AreEqual("alpha_A", chain.DisplayName());
        }

        [Test]
        public void NonSubunitMoleculesKeepShortName()
        {
            var chain = new PdbChain { Id = 'J', SubunitName = "ATPASE INHIBITOR, MITOCHONDRIAL" };
            Assert.AreEqual("atpase inhibitor_J", chain.DisplayName());
        }

        [Test]
        public void BlankNameFallsBackToChain()
        {
            var chain = new PdbChain { Id = ' ', SubunitName = null };
            Assert.AreEqual("chain_x", chain.DisplayName());
        }
    }

    public class SubunitHierarchyTests
    {
        [Test]
        public void BuildsPerSubunitHierarchyWithCorrectPartitions()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("COMPND    MOL_ID: 1;");
            sb.AppendLine("COMPND    MOLECULE: ATP SYNTHASE SUBUNIT ALPHA;");
            sb.AppendLine("COMPND    CHAIN: A;");
            sb.AppendLine("COMPND    MOL_ID: 2;");
            sb.AppendLine("COMPND    MOLECULE: ATP SYNTHASE SUBUNIT BETA;");
            sb.AppendLine("COMPND    CHAIN: B;");
            int serial = 1;
            for (int seq = 1; seq <= 5; seq++)
                sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "GLY", 'A', seq,
                    new Vector3((seq - 1) * 3.8f, 0f, 0f), " C"));
            for (int seq = 1; seq <= 4; seq++)
                sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "GLY", 'B', seq,
                    new Vector3((seq - 1) * 3.8f, 20f, 0f), " C"));
            var pdb = PdbStructureTests.ParseText(sb.ToString());

            var root = new GameObject("MoleculeTestRoot");
            var renderer = new MoleculeRenderer(root.transform, 0.1f);
            renderer.Load(pdb);

            Assert.AreEqual(2, renderer.SubunitCount);
            Assert.AreEqual("alpha_A", renderer.GetSubunit('A')?.name);
            Assert.AreEqual("beta_B", renderer.GetSubunit('B')?.name);
            Assert.IsNull(renderer.GetSubunit('Z'));

            // hierarchy shape: root -> Subunits -> alpha_A -> Cartoon
            var subunitsRoot = root.transform.Find("Subunits");
            Assert.IsNotNull(subunitsRoot);
            Assert.IsNotNull(subunitsRoot.Find("alpha_A/Cartoon"));

            renderer.Dispose();          // GraphicsBuffers first
            Object.DestroyImmediate(root); // cascades into subunit children
        }
    }

    public class RootTransformTests
    {
        [Test]
        public void AtomsFollowTheMoleculeRootExactlyOnce()
        {
            // regression: draws used root.localToWorld * subunit.localToWorld, but a subunit
            // already lives under the root — every root rotation was applied twice (Inspector
            // X = 30° drew the atoms at 60°; X then Y turned them about no recognisable world
            // axis), so the spheres drifted off their own cartoon mesh once the root moved
            var root = new GameObject("MoleculeTestRoot");
            var renderer = new MoleculeRenderer(root.transform, 0.1f);
            renderer.Load(PdbStructureTests.ParseText(PdbStructureTests.BuildSyntheticPdb()));

            // single axis: the Inspector angle lands once, not doubled
            root.transform.rotation = Quaternion.Euler(30f, 0f, 0f);
            float tilt = Vector3.Angle(Vector3.up, renderer.GetAtomObjectToWorld('A').MultiplyVector(Vector3.up));
            Assert.AreEqual(30f, tilt, 0.01f);

            // combined axes + translation: the draw matrix IS the subunit's transform — the one
            // Unity drives the cartoon mesh with — hence the molecule root's, once
            root.transform.SetPositionAndRotation(new Vector3(3f, -2f, 5f), Quaternion.Euler(30f, 40f, 0f));
            var atomToWorld = renderer.GetAtomObjectToWorld('A');
            var subunit = renderer.GetSubunit('A').transform;
            AssertMatrixEqual(subunit.localToWorldMatrix, atomToWorld);
            var cartoon = subunit.Find("Cartoon");
            Assert.IsNotNull(cartoon, "chain A has CA atoms, so a ribbon node is expected");
            AssertMatrixEqual(cartoon.localToWorldMatrix, atomToWorld);
            AssertMatrixEqual(root.transform.localToWorldMatrix, atomToWorld);

            // and a spinning subunit (SubunitSpin) still composes on top of the rotated root
            subunit.Rotate(0f, 0f, 25f);
            AssertMatrixEqual(subunit.localToWorldMatrix, renderer.GetAtomObjectToWorld('A'));

            renderer.Dispose();            // GraphicsBuffers first
            Object.DestroyImmediate(root); // cascades into subunit children
        }

        [Test]
        public void AtomRadiiFollowTheHierarchyScale()
        {
            // regression: radii live in the vertex buffer, outside the object-to-world matrix,
            // and the shader used them as-is — a root scaled 2x spread the atoms out at their
            // old size (a lacy cloud of gaps) while the cartoon and surface scaled normally
            var root = new GameObject("MoleculeTestRoot");
            root.transform.localScale = Vector3.one * 2f;
            var renderer = new MoleculeRenderer(root.transform, 0.1f);
            renderer.Load(PdbStructureTests.ParseText(PdbStructureTests.BuildSyntheticPdb()));
            Assert.AreEqual(2f, renderer.GetAtomRadiusScale('A'), 1e-4f);

            renderer.GetSubunit('A').transform.localScale = Vector3.one * 3f; // composes with the root
            Assert.AreEqual(6f, renderer.GetAtomRadiusScale('A'), 1e-3f);

            renderer.Dispose();            // GraphicsBuffers first
            Object.DestroyImmediate(root); // cascades into subunit children
        }

        [Test]
        public void RadiusScaleSurvivesMirrorAndNonUniformScale()
        {
            Assert.AreEqual(1f, MoleculeRenderer.AtomRadiusScale(new Vector3(-1f, 1f, 1f)), 1e-5f, "a mirror keeps the radius");
            Assert.AreEqual(2f, MoleculeRenderer.AtomRadiusScale(new Vector3(8f, 1f, 1f)), 1e-4f, "non-uniform: the volume-equivalent scale");
            Assert.Greater(MoleculeRenderer.AtomRadiusScale(new Vector3(0f, 1f, 1f)), 0f, "a collapsed axis is floored, never zero");
        }

        [Test]
        public void WorldBoundsFollowTheMoleculeRoot()
        {
            // regression: WorldBounds was a snapshot centred on the world origin, so camera
            // auto-fit framed empty space once a viewer sat away from the origin
            var root = new GameObject("MoleculeTestRoot");
            var renderer = new MoleculeRenderer(root.transform, 0.1f);
            renderer.Load(PdbStructureTests.ParseText(PdbStructureTests.BuildSyntheticPdb()));
            var atOrigin = renderer.WorldBounds;
            AssertVectorEqual(Vector3.zero, atOrigin.center);

            root.transform.position = new Vector3(3f, -2f, 5f); // moved AFTER Load
            AssertVectorEqual(new Vector3(3f, -2f, 5f), renderer.WorldBounds.center);

            root.transform.localScale = Vector3.one * 2f;
            AssertVectorEqual(atOrigin.size * 2f, renderer.WorldBounds.size);

            root.transform.localScale = Vector3.one;
            root.transform.rotation = Quaternion.Euler(0f, 0f, 90f); // x/y extents swap exactly
            var rotated = renderer.WorldBounds;
            Assert.AreEqual(atOrigin.extents.x, rotated.extents.y, 1e-4f);
            Assert.AreEqual(atOrigin.extents.y, rotated.extents.x, 1e-4f);
            Assert.AreEqual(atOrigin.extents.z, rotated.extents.z, 1e-4f);
            AssertVectorEqual(new Vector3(3f, -2f, 5f), rotated.center);

            renderer.Dispose();            // GraphicsBuffers first
            Object.DestroyImmediate(root); // cascades into subunit children
        }

        [Test]
        public void AutoFitBoundsUnionsTheViewersThatAutoFit()
        {
            var own = new Bounds(new Vector3(0f, 0f, 40f), new Vector3(2f, 2f, 2f));
            Assert.AreEqual(own, MoleculeRenderer.AutoFitBounds(own, null));

            var root = new GameObject("MoleculeTestRoot");
            root.transform.position = new Vector3(30f, 0f, 0f);
            var renderer = new MoleculeRenderer(root.transform, 0.1f);
            Assert.AreEqual(own, MoleculeRenderer.AutoFitBounds(own, new[] { renderer }), "a peer that is not loaded yet contributes nothing");

            renderer.Load(PdbStructureTests.ParseText(PdbStructureTests.BuildSyntheticPdb()));
            var peer = renderer.WorldBounds;
            var frame = MoleculeRenderer.AutoFitBounds(own, new[] { renderer });
            // compare the corners directly: Bounds.Contains uses strict inequalities, so a
            // member's own corner — which defines the union's boundary — is never "contained"
            AssertVectorEqual(Vector3.Min(own.min, peer.min), frame.min);
            AssertVectorEqual(Vector3.Max(own.max, peer.max), frame.max);
            Assert.Greater(frame.size.x, own.size.x);

            renderer.Dispose();            // GraphicsBuffers first
            Object.DestroyImmediate(root); // cascades into subunit children
        }

        static void AssertMatrixEqual(Matrix4x4 expected, Matrix4x4 actual)
        {
            for (int i = 0; i < 16; i++)
                Assert.AreEqual(expected[i], actual[i], 1e-5f, $"matrix element {i}");
        }

        static void AssertVectorEqual(Vector3 expected, Vector3 actual)
        {
            Assert.AreEqual(expected.x, actual.x, 1e-4f, "x");
            Assert.AreEqual(expected.y, actual.y, 1e-4f, "y");
            Assert.AreEqual(expected.z, actual.z, 1e-4f, "z");
        }
    }
}

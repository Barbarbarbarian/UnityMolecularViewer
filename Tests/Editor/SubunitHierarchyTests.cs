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

        static void AssertMatrixEqual(Matrix4x4 expected, Matrix4x4 actual)
        {
            for (int i = 0; i < 16; i++)
                Assert.AreEqual(expected[i], actual[i], 1e-5f, $"matrix element {i}");
        }
    }
}

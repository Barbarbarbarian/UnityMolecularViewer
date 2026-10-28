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
}

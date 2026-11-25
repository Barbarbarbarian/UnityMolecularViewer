// Molecular Viewer — EditMode tests for the BraidKit integration surface:
// per-chain FASTA export (sequence view hand-off) and residue highlighting
// (analysis results rendered back onto the structure).

using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace MolecularViewer.Tests
{
    public class ChainFastaExportTests
    {
        static string TempDir()
        {
            string dir = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
                "Temp", "fasta_tests", System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Test]
        public void WritesOneFilePerChainWithOneLetterSequence()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", 1, " CA ", "ALA", 'A', 1, new Vector3(0f, 0f, 0f), " C"));
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", 2, " CA ", "GLY", 'A', 2, new Vector3(3.8f, 0f, 0f), " C"));
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", 3, " CA ", "MSE", 'A', 3, new Vector3(7.6f, 0f, 0f), "SE")); // selenomethionine -> M
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", 4, " CA ", "XYZ", 'A', 4, new Vector3(11.4f, 0f, 0f), " C")); // unknown -> X
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", 5, " CA ", "MET", 'B', 1, new Vector3(0f, 20f, 0f), " S"));
            sb.AppendLine(PdbStructureTests.AtomLine("HETATM", 6, " O  ", "HOH", 'A', 60, new Vector3(99f, 0f, 0f), " O")); // water: never a residue
            var pdb = PdbStructureTests.ParseText(sb.ToString());

            string dir = TempDir();
            var paths = pdb.WriteChainFastas(dir, "6j5j");

            Assert.AreEqual(2, paths.Count, "one file per polymer chain, water excluded");
            string a = File.ReadAllText(paths[0]);
            Assert.AreEqual(Path.Combine(dir, "6j5j_chain_A.fasta"), paths[0]);
            StringAssert.StartsWith(">6j5j_chain_A subunit=", a);
            StringAssert.Contains("residues=4", a);
            StringAssert.Contains("resSeq 1-4", a);
            StringAssert.Contains("(ATOM-derived; numbering may be non-contiguous)", a);
            StringAssert.Contains("AGMX", a);

            string b = File.ReadAllText(paths[1]);
            StringAssert.StartsWith(">6j5j_chain_B", b);
            StringAssert.Contains("M", b);

            Directory.Delete(dir, true);
        }

        [Test]
        public void HeaderRecordsNonContiguousNumbering()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", 1, " CA ", "GLY", 'A', 10, new Vector3(0f, 0f, 0f), " C"));
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", 2, " CA ", "GLY", 'A', 20, new Vector3(3.8f, 0f, 0f), " C"));
            var pdb = PdbStructureTests.ParseText(sb.ToString());

            string dir = TempDir();
            var paths = pdb.WriteChainFastas(dir, "test");
            string content = File.ReadAllText(paths[0]);
            StringAssert.Contains("resSeq 10-20", content);
            StringAssert.Contains("GG", content);

            Directory.Delete(dir, true);
        }

        [Test]
        public void CaseCollidingChainIdsGetDistinctFiles()
        {
            // 6J5J regression: it has chains A..S AND a..u, and Windows file systems are
            // case-insensitive — chain_a's file silently overwrote chain_A's (21 files for 30
            // chains). Colliding ids must get a numeric suffix; the header keeps the true id.
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", 1, " CA ", "GLY", 'A', 1, new Vector3(0f, 0f, 0f), " C"));
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", 2, " CA ", "MET", 'a', 1, new Vector3(0f, 20f, 0f), " S"));
            var pdb = PdbStructureTests.ParseText(sb.ToString());
            Assert.AreEqual(2, pdb.Chains.Count, "the parser must keep 'A' and 'a' as distinct chains");

            string dir = TempDir();
            var paths = pdb.WriteChainFastas(dir, "6j5j");
            Assert.AreEqual(2, paths.Count, "both chains must survive on a case-insensitive file system");
            var lower = paths.ConvertAll(p => p.ToLowerInvariant());
            CollectionAssert.AllItemsAreUnique(lower, "file names must not collide case-insensitively");

            // 'A' is seen first and keeps the plain name; 'a' gets the numeric suffix
            Assert.IsTrue(paths[0].EndsWith("6j5j_chain_A.fasta"));
            Assert.IsTrue(paths[1].EndsWith("6j5j_chain_a_2.fasta"));

            string a = File.ReadAllText(paths[0]);
            StringAssert.Contains(">6j5j_chain_A subunit=", a, "the header carries the true uppercase id");
            StringAssert.Contains("G", a);
            string m = File.ReadAllText(paths[1]);
            StringAssert.Contains(">6j5j_chain_a subunit=", m, "the header carries the true lowercase id");
            StringAssert.Contains("M", m);

            Directory.Delete(dir, true);
        }

        [Test]
        public void LongSequencesWrapAtSixty()
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 1; i <= 70; i++)
                sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", i, " CA ", "GLY", 'A', i, new Vector3(i * 3.8f, 0f, 0f), " C"));
            var pdb = PdbStructureTests.ParseText(sb.ToString());

            string dir = TempDir();
            var paths = pdb.WriteChainFastas(dir, "wrap");
            string content = File.ReadAllText(paths[0]);
            var bodyLines = content.Split('\n');
            Assert.AreEqual(60, bodyLines[1].Length, "first sequence line");
            Assert.AreEqual(10, bodyLines[2].Length, "second sequence line");
            Assert.AreEqual("", bodyLines[3], "trailing newline only");

            Directory.Delete(dir, true);
        }
    }

    public class ResidueHighlightTests
    {
        const float Dim = 0.35f;
        static readonly Vector4 Amber = new Vector4(1f, 0.85f, 0.25f, 1f);

        /// <summary>5 GLY residues (seq 1..5, N/CA/O each, 3.8 Å apart) on chain A.</summary>
        static PdbStructure BuildFiveResidueChain()
        {
            var sb = new System.Text.StringBuilder();
            int serial = 1;
            for (int i = 1; i <= 5; i++)
            {
                float x = i * 3.8f;
                sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " N  ", "GLY", 'A', i, new Vector3(x - 1.2f, 0f, 0f), " N"));
                sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "GLY", 'A', i, new Vector3(x, 0f, 0f), " C"));
                sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " O  ", "GLY", 'A', i, new Vector3(x + 1.2f, 0f, 0f), " O"));
            }
            return PdbStructureTests.ParseText(sb.ToString());
        }

        [Test]
        public void HighlightTintsSelectedDimmedOthersAndClears()
        {
            var pdb = BuildFiveResidueChain();
            var root = new GameObject("MoleculeTestRoot");
            var renderer = new MoleculeRenderer(root.transform, 0.1f);
            renderer.Load(pdb);

            var chain = pdb.Chains[0];
            int ca3 = chain.Residues[2].CaAtom; // resSeq 3
            int ca1 = chain.Residues[0].CaAtom; // resSeq 1
            Assert.Greater(ca3, 0);
            Assert.Greater(ca1, 0);
            Assert.IsTrue(renderer.TryGetAtomColor(ca3, out var before3));

            renderer.SetResidueHighlights('A', new[] { 3 });
            Assert.IsTrue(renderer.HasResidueHighlights);
            Assert.IsTrue(renderer.TryGetAtomColor(ca3, out var tinted));
            AssertVector(tinted, Amber, "selected residue renders in the tint");
            Assert.IsTrue(renderer.TryGetAtomColor(ca1, out var dimmed));
            // dim = brightness only; alpha is governed by Shell Alpha, never by the highlight
            AssertVector(dimmed, new Vector4(before3.x * Dim, before3.y * Dim, before3.z * Dim, 1f), "other atoms dim");

            renderer.SetResidueHighlights('A', new int[0]); // empty list clears the chain
            Assert.IsFalse(renderer.HasResidueHighlights);
            Assert.IsTrue(renderer.TryGetAtomColor(ca3, out var restored));
            AssertVector(restored, before3, "cleared: back to base");

            renderer.Dispose();
            Object.DestroyImmediate(root);
        }

        [Test]
        public void UnknownResidueNumberJustDimsTheChain()
        {
            var pdb = BuildFiveResidueChain();
            var root = new GameObject("MoleculeTestRoot");
            var renderer = new MoleculeRenderer(root.transform, 0.1f);
            renderer.Load(pdb);
            var chain = pdb.Chains[0];
            int ca3 = chain.Residues[2].CaAtom;
            int ca1 = chain.Residues[0].CaAtom;
            var baseCpkCarbon = new Vector4(0.56f, 0.56f, 0.56f, 1f); // PdbElements: C = 0.56 grey

            renderer.SetResidueHighlights('A', new[] { 999 }); // no such residue: nothing is tinted
            Assert.IsTrue(renderer.TryGetAtomColor(ca3, out var c3));
            AssertVector(c3, new Vector4(0.56f * Dim, 0.56f * Dim, 0.56f * Dim, 1f), "unknown resSeq: every real atom dims");
            Assert.IsTrue(renderer.TryGetAtomColor(ca1, out var c1));
            AssertVector(c1, new Vector4(0.56f * Dim, 0.56f * Dim, 0.56f * Dim, 1f), "unknown resSeq: dim too");

            renderer.ClearResidueHighlights();
            Assert.IsTrue(renderer.TryGetAtomColor(ca3, out var restored));
            AssertVector(restored, baseCpkCarbon, "clear restores the CPK color");

            renderer.Dispose();
            Object.DestroyImmediate(root);
        }

        [Test]
        public void HighlightComposesWithSasaBurial()
        {
            var pdb = BuildFiveResidueChain();
            var root = new GameObject("MoleculeTestRoot");
            var renderer = new MoleculeRenderer(root.transform, 0.1f);
            renderer.Load(pdb);
            var chain = pdb.Chains[0];
            int ca1 = chain.Residues[0].CaAtom;
            int ca3 = chain.Residues[2].CaAtom;
            var access = MoleculeRenderer.ComputeAccessibility(pdb);

            renderer.SasaAO = true;
            renderer.SasaStrength = 0.5f;
            renderer.SetResidueHighlights('A', new[] { 3 }, null, Dim);

            Assert.IsTrue(renderer.TryGetAtomColor(ca3, out var selected));
            AssertVector(selected, Amber, "the tint wins over burial for selected residues");

            float burial = 1f - 0.5f * (1f - access[ca1]); // SASA component
            Assert.IsTrue(renderer.TryGetAtomColor(ca1, out var other));
            float shaded = 0.56f * burial * Dim;
            AssertVector(other, new Vector4(shaded, shaded, shaded, 1f), "others = base x burial x dim");

            renderer.ClearResidueHighlights();
            Assert.IsTrue(renderer.TryGetAtomColor(ca1, out var noDim));
            float burialOnly = 0.56f * burial;
            AssertVector(noDim, new Vector4(burialOnly, burialOnly, burialOnly, 1f), "clear restores burial-only shading");

            renderer.Dispose();
            Object.DestroyImmediate(root);
        }

        [Test]
        public void RibbonsDimWithTheHighlightedChain()
        {
            var root = new GameObject("MoleculeTestRoot");
            var renderer = new MoleculeRenderer(root.transform, 0.1f);
            renderer.Load(PdbStructureTests.ParseText(PdbStructureTests.BuildSyntheticPdb()));
            var cartoon = renderer.GetSubunit('A').transform.Find("Cartoon");
            Assert.IsNotNull(cartoon, "the synthetic fixture builds a ribbon for chain A");
            var material = cartoon.GetComponent<MeshRenderer>().sharedMaterial;
            var baseColor = MoleculeRenderer.ChainPaletteColor(0);

            renderer.SetResidueHighlights('A', new[] { 7 });
            Assert.AreEqual(baseColor.r * Dim, material.color.r, 1e-4f, "the ribbon dims with its chain");
            Assert.AreEqual(baseColor.g * Dim, material.color.g, 1e-4f);

            renderer.ClearResidueHighlights();
            Assert.AreEqual(baseColor.r, material.color.r, 1e-4f, "clear restores the palette color");

            renderer.Dispose();
            Object.DestroyImmediate(root);
        }

        static void AssertVector(Vector4 actual, Vector4 expected, string message)
        {
            Assert.AreEqual(expected.x, actual.x, 1e-4f, message + " (x)");
            Assert.AreEqual(expected.y, actual.y, 1e-4f, message + " (y)");
            Assert.AreEqual(expected.z, actual.z, 1e-4f, message + " (z)");
            Assert.AreEqual(expected.w, actual.w, 1e-4f, message + " (w)");
        }
    }
}

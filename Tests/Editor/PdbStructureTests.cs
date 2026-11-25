// Molecular Viewer — EditMode tests for PDB parsing and cartoon mesh generation.

using System.Globalization;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace MolecularViewer.Tests
{
    public class PdbStructureTests
    {
        const string FixtureRelPath = "Packages/com.cybermaestro.moleculeviewer/Tests/Editor/Fixtures/one_atom.pdb";

        [Test]
        public void ParsesOneAtomFixture()
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            string path = Path.Combine(projectRoot, FixtureRelPath);
            Assume.That(File.Exists(path), "fixture missing: " + path);

            var pdb = PdbStructure.Parse(File.ReadAllText(path));

            Assert.AreEqual(1, pdb.Atoms.Count);
            var atom = pdb.Atoms[0];
            Assert.AreEqual(PdbElements.IdOf("N"), atom.ElementId);
            Assert.IsTrue(atom.Polymer);
            Assert.AreEqual(10.0f, atom.Position.x, 0.001f);
            Assert.AreEqual(10.0f, atom.Position.y, 0.001f);
            Assert.AreEqual(10.0f, atom.Position.z, 0.001f);

            Assert.AreEqual(1, pdb.Chains.Count);
            Assert.AreEqual('A', pdb.Chains[0].Id);

            // the fixture's single atom is a backbone N — the residue has no CA
            var residue = pdb.Chains[0].Residues[0];
            Assert.AreEqual(1, residue.Seq);
            Assert.AreEqual("MET", residue.Name);
            Assert.AreEqual(-1, residue.CaAtom);
            Assert.AreEqual(SecondaryStructure.Coil, residue.SS);
        }

        [Test]
        public void ParsesSyntheticSecondaryStructure()
        {
            var pdb = PdbStructure.Parse(BuildSyntheticPdb());

            // 8 CA atoms kept; HOH water, altLoc B and hydrogen are filtered out
            Assert.AreEqual(8, pdb.Atoms.Count);

            var chainA = pdb.Chains[0];
            Assert.AreEqual('A', chainA.Id);
            StringAssert.Contains("SUBUNIT ALPHA", chainA.SubunitName);
            Assert.AreEqual(8, chainA.Residues.Count);

            Assert.AreEqual(SecondaryStructure.Helix, chainA.BySeq[7].SS);
            Assert.AreEqual(SecondaryStructure.Helix, chainA.BySeq[8].SS);
            Assert.AreEqual(SecondaryStructure.Helix, chainA.BySeq[9].SS);
            Assert.AreEqual(SecondaryStructure.Coil, chainA.BySeq[10].SS);
            Assert.AreEqual(SecondaryStructure.Sheet, chainA.BySeq[11].SS);
            Assert.AreEqual(SecondaryStructure.Sheet, chainA.BySeq[12].SS);
            Assert.AreEqual(SecondaryStructure.Sheet, chainA.BySeq[13].SS);
            Assert.AreEqual(SecondaryStructure.Coil, chainA.BySeq[14].SS);

            // CA atoms were indexed for cartoon building
            Assert.Greater(chainA.BySeq[7].CaAtom, -1);
            Assert.Greater(chainA.BySeq[11].CaAtom, -1);
        }

        [Test]
        public void UnknownElementFallsBackToDefaultEntry()
        {
            var pdb = PdbStructure.Parse(AtomLine("ATOM  ", 1, " X1", "XYZ", 'A', 1, new Vector3(1f, 2f, 3f), "XX"));
            Assert.AreEqual(1, pdb.Atoms.Count);
            Assert.AreEqual(PdbElements.Table.Length - 1, pdb.Atoms[0].ElementId);
            Assert.AreEqual(PdbElements.Default.VdwRadius, PdbElements.Table[pdb.Atoms[0].ElementId].VdwRadius);
        }

        [Test]
        public void BuildPosRadiusCentersAndScales()
        {
            var text = AtomLine("ATOM  ", 1, " CA ", "GLY", 'A', 1, new Vector3(0f, 0f, 0f), " C")
                     + "\n"
                     + AtomLine("ATOM  ", 2, " CA ", "GLY", 'A', 2, new Vector3(10f, 0f, 0f), " C");
            var pdb = PdbStructure.Parse(text);

            var data = pdb.BuildPosRadius(0.1f);
            Assert.AreEqual(2, data.Length);
            // centered on the midpoint (x=5Å) and scaled to nm
            Assert.AreEqual(-0.5f, data[0].x, 0.0001f);
            Assert.AreEqual(0.5f, data[1].x, 0.0001f);
            float expectedRadius = PdbElements.Table[PdbElements.IdOf("C")].VdwRadius * 0.1f;
            Assert.AreEqual(expectedRadius, data[0].w, 0.0001f);
        }

        // ------------------------------------------------------------------ helpers

        internal static PdbStructure ParseText(string text) => PdbStructure.Parse(text);

        internal static string BuildSyntheticPdb()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("HEADER    TEST");
            sb.AppendLine("TITLE     TEST STRUCTURE");
            sb.AppendLine("COMPND    MOL_ID: 1;");
            sb.AppendLine("COMPND    MOLECULE: ATP SYNTHASE SUBUNIT ALPHA;");
            sb.AppendLine("COMPND    CHAIN: A;");
            sb.AppendLine(HelixLine(1, "AA1", "ALA", 'A', 7, "ALA", 'A', 9));
            sb.AppendLine(SheetLine(1, "AA1", 2, "GLY", 'A', 11, "VAL", 'A', 13));
            int serial = 1;
            for (int seq = 7; seq <= 14; seq++)
                sb.AppendLine(AtomLine("ATOM  ", serial++, " CA ", seq % 2 == 0 ? "GLY" : "ALA", 'A', seq,
                    new Vector3(seq * 3.8f, 0f, 0f), " C"));
            // filtered records: water, altLoc B, hydrogen
            sb.AppendLine(AtomLine("HETATM", serial++, " O  ", "HOH", 'A', 60, new Vector3(99f, 0f, 0f), " O"));
            sb.AppendLine(AtomLine("ATOM  ", serial++, " CA ", "ALA", 'A', 15, new Vector3(57f, 0f, 0f), " C")
                         .Remove(16, 1).Insert(16, "B")); // altLoc column = B
            sb.AppendLine(AtomLine("ATOM  ", serial++, " H  ", "ALA", 'A', 15, new Vector3(58f, 0f, 0f), " H"));
            sb.AppendLine("END");
            return sb.ToString();
        }

        internal static string AtomLine(string record, int serial, string atomName, string resName, char chain,
            int resSeq, Vector3 p, string element)
        {
            return record.PadRight(6)
                 + serial.ToString(CultureInfo.InvariantCulture).PadLeft(5)
                 + " "
                 + atomName.PadLeft(4)
                 + " "                                       // altLoc
                 + resName.PadLeft(3)
                 + " "
                 + chain
                 + resSeq.ToString(CultureInfo.InvariantCulture).PadLeft(4)
                 + "    "                                    // icode + gap to x (cols 27-30)
                 + p.x.ToString("F3", CultureInfo.InvariantCulture).PadLeft(8)
                 + p.y.ToString("F3", CultureInfo.InvariantCulture).PadLeft(8)
                 + p.z.ToString("F3", CultureInfo.InvariantCulture).PadLeft(8)
                 + "  1.00" + " 20.00"                       // occupancy 55-60, B-factor 61-66
                 + new string(' ', 10)                       // cols 67-76
                 + element.PadLeft(2);                       // cols 77-78
        }

        internal static string HelixLine(int serial, string id, string resName, char chain, int seq,
            string endResName, char endChain, int endSeq)
        {
            return "HELIX  ".PadRight(7)
                 + serial.ToString(CultureInfo.InvariantCulture).PadLeft(3)  // cols 8-10
                 + " "
                 + id.PadRight(3)                                            // cols 12-14
                 + " "
                 + resName.PadLeft(3)                                        // cols 16-18
                 + " "
                 + chain                                                     // col 20
                 + " "
                 + seq.ToString(CultureInfo.InvariantCulture).PadLeft(4)     // cols 22-25
                 + "  "                                                      // icode (27) + gap
                 + endResName.PadLeft(3)                                     // cols 28-30
                 + " "
                 + endChain                                                  // col 32
                 + " "
                 + endSeq.ToString(CultureInfo.InvariantCulture).PadLeft(4); // cols 34-37
        }

        internal static string SheetLine(int serial, string id, int numStrands, string resName, char chain, int seq,
            string endResName, char endChain, int endSeq)
        {
            return "SHEET  ".PadRight(7)
                 + serial.ToString(CultureInfo.InvariantCulture).PadLeft(3)   // cols 8-10
                 + " "
                 + id.PadRight(3)                                             // cols 12-14
                 + numStrands.ToString(CultureInfo.InvariantCulture).PadLeft(2) // cols 15-16
                 + " "
                 + resName.PadLeft(3)                                         // cols 18-20
                 + " "
                 + chain                                                      // col 22
                 + seq.ToString(CultureInfo.InvariantCulture).PadLeft(4)      // cols 23-26
                 + "  "                                                       // icode (27) + gap
                 + endResName.PadLeft(3)                                      // cols 29-31
                 + " "
                 + endChain                                                   // col 33
                 + endSeq.ToString(CultureInfo.InvariantCulture).PadLeft(4);  // cols 34-37
        }
    }
}

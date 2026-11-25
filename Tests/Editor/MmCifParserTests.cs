// Molecular Viewer — EditMode tests for mmCIF parsing (synthetic + real files).

using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace MolecularViewer.Tests
{
    public class MmCifParserTests
    {
        const string FixturesRel = "Packages/com.cybermaestro.moleculeviewer/Tests/Editor/Fixtures";

        [Test]
        public void ParsesSyntheticMmCif()
        {
            var pdb = MmCifParser.Parse(SyntheticCif);

            // HOH water skipped, ATP ligand kept → 4 ATOM + 1 HETATM
            Assert.AreEqual(5, pdb.Atoms.Count);
            StringAssert.Contains("SYNTHETIC", pdb.Title); // multiline semicolon value

            Assert.AreEqual(1, pdb.Chains.Count);
            var chainA = pdb.Chains[0];
            Assert.AreEqual('A', chainA.Id);
            StringAssert.Contains("Subunit Alpha", chainA.SubunitName);
            Assert.AreEqual("alpha_A", chainA.DisplayName());

            Assert.AreEqual(SecondaryStructure.Helix, chainA.BySeq[1].SS);
            Assert.AreEqual(SecondaryStructure.Helix, chainA.BySeq[3].SS);
            Assert.Greater(chainA.BySeq[1].CaAtom, -1);

            // ligand atom survived with its coordinates
            var ligand = pdb.Atoms[pdb.Atoms.Count - 1];
            Assert.AreEqual(60f, ligand.Position.x, 0.001f);
            Assert.IsFalse(ligand.Polymer);
        }

        [Test]
        public void ParsesRealCrambin()
        {
            var pdb = ParseFixture("1CRN.cif");
            Assume.That(pdb, Is.Not.Null);

            Assert.Greater(pdb.Atoms.Count, 300, "crambin should carry 300+ atoms (waters filtered)");
            Assert.Less(pdb.Atoms.Count, 450);
            Assert.AreEqual(1, pdb.Chains.Count);
            Assert.AreEqual(46, pdb.Chains[0].Residues.Count, "crambin has 46 residues");
            StringAssert.Contains("CRAMBIN", pdb.Title.ToUpperInvariant());

            int helixOrSheet = 0;
            foreach (var r in pdb.Chains[0].Residues)
                if (r.SS != SecondaryStructure.Coil) helixOrSheet++;
            Assert.Greater(helixOrSheet, 10, "crambin has substantial secondary structure");
        }

        [Test]
        public void ParsesRealAlphaFoldModel()
        {
            var pdb = ParseFixture("AF-P01308-F1-model_v6.cif");
            Assume.That(pdb, Is.Not.Null);

            Assert.Greater(pdb.Atoms.Count, 500, "110-residue insulin precursor, heavy atoms only");
            Assert.AreEqual(1, pdb.Chains.Count);
            Assert.IsNotNull(pdb.Chains[0].SubunitName, "AlphaFold mmCIF carries entity descriptions");
            Assert.AreEqual("A", pdb.Chains[0].Id.ToString().Trim());
        }

        [Test]
        public void MmCifMatchesLegacyPdbOnSameStructure()
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            string cifPath = Path.Combine(projectRoot, "Assets/StreamingAssets/Pdb/6J5J.cif");
            string pdbPath = Path.Combine(projectRoot, "Assets/StreamingAssets/Pdb/6J5J.pdb");
            Assume.That(File.Exists(cifPath), "6J5J.cif fixture missing");
            Assume.That(File.Exists(pdbPath), "6J5J.pdb fixture missing");

            var fromCif = MmCifParser.Parse(File.ReadAllText(cifPath));
            var fromPdb = PdbStructure.Parse(File.ReadAllText(pdbPath));

            // the mmCIF is the archive's canonical form of the same deposition —
            // the two parsers must agree on the physical content
            Assert.AreEqual(fromPdb.Atoms.Count, fromCif.Atoms.Count, "identical atom counts");
            Assert.AreEqual(fromPdb.Chains.Count, fromCif.Chains.Count, "identical chain counts");
            for (int i = 0; i < fromPdb.Chains.Count && i < fromCif.Chains.Count; i++)
                Assert.AreEqual(fromPdb.Chains[i].Id, fromCif.Chains[i].Id, $"chain order {i}");

            for (int i = 0; i < Mathf.Min(fromPdb.Atoms.Count, fromCif.Atoms.Count); i += 997) // stride sample
            {
                Assert.AreEqual(fromPdb.Atoms[i].Position.x, fromCif.Atoms[i].Position.x, 0.001f, $"atom {i} x");
                Assert.AreEqual(fromPdb.Atoms[i].Position.y, fromCif.Atoms[i].Position.y, 0.001f, $"atom {i} y");
                Assert.AreEqual(fromPdb.Atoms[i].Position.z, fromCif.Atoms[i].Position.z, 0.001f, $"atom {i} z");
                Assert.AreEqual(fromPdb.Atoms[i].ElementId, fromCif.Atoms[i].ElementId, $"atom {i} element");
                Assert.AreEqual(fromPdb.Atoms[i].ChainIndex, fromCif.Atoms[i].ChainIndex, $"atom {i} chain");
            }
        }

        [Test]
        public void LoaderAutoDetectsByExtensionAndContent()
        {
            Assert.IsInstanceOf<PdbStructure>(PdbLoader.ParseContent(SyntheticCif, "x.cif"));
            var sniffed = PdbLoader.ParseContent(SyntheticCif, null); // content sniffing: data_ header
            Assert.AreEqual(5, sniffed.Atoms.Count);
        }

        PdbStructure ParseFixture(string name)
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            string path = Path.Combine(projectRoot, FixturesRel, name);
            if (!File.Exists(path)) return null;
            return MmCifParser.Parse(File.ReadAllText(path));
        }

        const string SyntheticCif = @"data_TEST
#
_struct.title
;SYNTHETIC MM CIF TEST
with a second line
;
#
_entity.id 1
_entity.type polymer
_entity.pdbx_description 'ATP Synthase Subunit Alpha'
#
_entity.id 2
_entity.type non-polymer
_entity.pdbx_description 'Adenosine triphosphate'
#
_struct_asym.id A
_struct_asym.entity_id 1
#
_struct_asym.id B
_struct_asym.entity_id 2
#
loop_
_struct_conf.conf_type_id
_struct_conf.beg_auth_asym_id
_struct_conf.beg_auth_seq_id
_struct_conf.end_auth_asym_id
_struct_conf.end_auth_seq_id
HELX_P A 1 A 3
#
loop_
_atom_site.group_PDB
_atom_site.id
_atom_site.type_symbol
_atom_site.label_atom_id
_atom_site.label_alt_id
_atom_site.label_comp_id
_atom_site.label_asym_id
_atom_site.label_entity_id
_atom_site.auth_asym_id
_atom_site.auth_seq_id
_atom_site.Cartn_x
_atom_site.Cartn_y
_atom_site.Cartn_z
_atom_site.pdbx_PDB_model_num
ATOM 1 C CA . GLY A 1 A 1 0.000 0.000 0.000 1
ATOM 2 C CA . GLY A 1 A 2 3.800 0.000 0.000 1
ATOM 3 C CA . GLY A 1 A 3 7.600 0.000 0.000 1
ATOM 4 N N . GLY A 1 A 3 9.100 1.000 0.000 1
HETATM 5 O O1 . HOH B 2 A 100 50.000 0.000 0.000 1
HETATM 6 P PG . ATP A 2 A 101 60.000 0.000 0.000 1
#
";
    }
}

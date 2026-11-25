// Molecular Viewer — EditMode tests for XTC trajectory reading (real fixture).

using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace MolecularViewer.Tests
{
    public class XtcReaderTests
    {
        const string FixturesRel = "Packages/com.cybermaestro.moleculeviewer/Tests/Editor/Fixtures";

        string FixturePath(string name)
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return Path.Combine(projectRoot, FixturesRel, name);
        }

        [Test]
        public void OpensCobrotoxinTrajectoryAndDecodesAllFrames()
        {
            string path = FixturePath("cobrotoxin.xtc");
            Assume.That(File.Exists(path), "cobrotoxin.xtc fixture missing");

            using var reader = new XtcReader(path);
            Assert.Greater(reader.AtomCount, 100, "cobrotoxin trajectory carries a full protein");
            Assert.Greater(reader.FrameCount, 1, "trajectory has multiple frames");

            var first = reader.ReadFrame(0);
            Assert.AreEqual(reader.AtomCount, first.PositionsNm.Length);
            foreach (var p in first.PositionsNm)
            {
                Assert.IsFalse(float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z), "NaN in decoded frame");
                Assert.IsFalse(float.IsInfinity(p.x) || float.IsInfinity(p.y) || float.IsInfinity(p.z));
            }

            // every frame decodes cleanly and deterministically
            var firstAgain = reader.ReadFrame(0);
            Assert.AreEqual(first.PositionsNm[0].x, firstAgain.PositionsNm[0].x, 1e-6f);
            for (int f = 1; f < reader.FrameCount; f++)
            {
                var frame = reader.ReadFrame(f);
                Assert.AreEqual(reader.AtomCount, frame.PositionsNm.Length);
            }
        }

        [Test]
        public void TrajectoryAtomsMoveBetweenFrames()
        {
            string path = FixturePath("cobrotoxin.xtc");
            Assume.That(File.Exists(path));

            using var reader = new XtcReader(path);
            var first = reader.ReadFrame(0);
            var last = reader.ReadFrame(reader.FrameCount - 1);

            float maxMove = 0f;
            for (int i = 0; i < first.PositionsNm.Length; i++)
                maxMove = Mathf.Max(maxMove, Vector3.Distance(first.PositionsNm[i], last.PositionsNm[i]));
            Assert.Greater(maxMove, 0.01f, "protein should move between first and last frame (nm)");
        }

        [Test]
        public void TopologyAtomsMapOntoTrajectoryViaSerials()
        {
            string pdbPath = FixturePath("cobrotoxin.pdb");
            string xtcPath = FixturePath("cobrotoxin.xtc");
            Assume.That(File.Exists(pdbPath), "cobrotoxin.pdb fixture missing");
            Assume.That(File.Exists(xtcPath));

            // the trajectory is a solvated system (SOL waters); the topology parses to
            // the protein only, and every kept atom must map into the frame via its serial
            var pdb = PdbStructure.Parse(File.ReadAllText(pdbPath), keepHydrogens: true);
            using var reader = new XtcReader(xtcPath);
            Assert.Less(pdb.Atoms.Count, reader.AtomCount, "waters should be filtered from the topology");

            int maxSerial = 0;
            foreach (var atom in pdb.Atoms)
            {
                Assert.Greater(atom.Serial, 0);
                maxSerial = Mathf.Max(maxSerial, atom.Serial);
            }
            Assert.AreEqual(reader.AtomCount, maxSerial, "the highest topology serial covers the trajectory");
        }
    }
}

// Molecular Viewer — EditMode smoke tests for cartoon mesh generation.

using NUnit.Framework;
using UnityEngine;

namespace MolecularViewer.Tests
{
    public class CartoonMeshBuilderTests
    {
        [Test]
        public void BuildsMeshForHelicalChain()
        {
            var pdb = PdbStructure.Parse(BuildChainPdb(6, SecondaryStructure.Helix));
            var meshes = CartoonMeshBuilder.Build(pdb, 0.1f);

            Assert.AreEqual(1, meshes.Count);
            var mesh = meshes[0].Mesh;

            Assert.Greater(mesh.vertexCount, 0);
            Assert.AreEqual(0, mesh.triangles.Length % 3);
            Assert.Greater(mesh.triangles.Length, 0);

            var bounds = mesh.bounds;
            // 6 residues × 3.8 Å spacing × 0.1 scale ≈ 1.9 span along X
            Assert.Greater(bounds.size.x, 1f, "ribbon should span the CA trace");
            Assert.LessOrEqual(bounds.size.x, 3f, "ribbon should not exceed the CA trace span");
        }

        [Test]
        public void AllVerticesAreFinite()
        {
            var pdb = PdbStructure.Parse(BuildChainPdb(10, SecondaryStructure.Sheet));
            var meshes = CartoonMeshBuilder.Build(pdb, 0.1f);

            Assert.AreEqual(1, meshes.Count);
            foreach (var v in meshes[0].Mesh.vertices)
            {
                Assert.IsFalse(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z), "NaN vertex in cartoon mesh");
                Assert.IsFalse(float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z), "infinite vertex");
            }
        }

        [Test]
        public void ShortChainsAreSkipped()
        {
            var pdb = PdbStructure.Parse(BuildChainPdb(2, SecondaryStructure.Coil));
            Assert.AreEqual(0, CartoonMeshBuilder.Build(pdb, 0.1f).Count);
        }

        [Test]
        public void SheetArrowTaperProducesFiniteMesh()
        {
            var pdb = PdbStructure.Parse(BuildChainPdb(5, SecondaryStructure.Sheet));
            var meshes = CartoonMeshBuilder.Build(pdb, 0.1f);
            Assert.AreEqual(1, meshes.Count);
            Assert.Greater(meshes[0].Mesh.vertexCount, 0);
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>A single chain of <paramref name="residueCount"/> CA atoms along +X
        /// (3.8 Å spacing) with O atoms offset in +Y, all assigned <paramref name="ss"/>.</summary>
        static string BuildChainPdb(int residueCount, SecondaryStructure ss)
        {
            var sb = new System.Text.StringBuilder();
            int endSeq = residueCount;
            if (ss == SecondaryStructure.Helix)
                sb.AppendLine(PdbStructureTests.HelixLine(1, "AA1", "ALA", 'A', 1, "ALA", 'A', endSeq));
            else if (ss == SecondaryStructure.Sheet)
                sb.AppendLine(PdbStructureTests.SheetLine(1, "AA1", 2, "GLY", 'A', 1, "VAL", 'A', endSeq));

            int serial = 1;
            for (int seq = 1; seq <= residueCount; seq++)
            {
                var ca = new Vector3((seq - 1) * 3.8f, 0f, 0f);
                sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "ALA", 'A', seq, ca, " C"));
                var o = ca + new Vector3(1.2f, 1.1f, 0f);
                sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " O  ", "ALA", 'A', seq, o, " O"));
            }
            sb.AppendLine("END");
            return sb.ToString();
        }
    }
}

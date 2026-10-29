// Molecular Viewer — EditMode tests for v2 features: chain alphas, baked AO,
// and molecular surface building.

using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace MolecularViewer.Tests
{
    public class ChainAlphaTests
    {
        [Test]
        public void EmptyFocusAppliesShellAlphaToAll()
        {
            var chains = MakeChains('A', 'B', 'C');
            var alphas = MoleculeRenderer.ComputeChainAlphas("", 0.25f, chains);
            Assert.AreEqual(new[] { 0.25f, 0.25f, 0.25f }, alphas);
        }

        [Test]
        public void FocusedChainStaysOpaqueOthersFade()
        {
            var chains = MakeChains('A', 'B', 'C');
            var alphas = MoleculeRenderer.ComputeChainAlphas("B", 0.25f, chains);
            Assert.AreEqual(0.25f, alphas[0], 1e-5f);
            Assert.AreEqual(1f, alphas[1], 1e-5f);
            Assert.AreEqual(0.25f, alphas[2], 1e-5f);
        }

        [Test]
        public void MultipleChainsCanBeFocused()
        {
            var chains = MakeChains('A', 'B', 'C');
            var alphas = MoleculeRenderer.ComputeChainAlphas("A,C", 0.1f, chains);
            Assert.AreEqual(new[] { 1f, 0.1f, 1f }, alphas);
        }

        static List<PdbChain> MakeChains(params char[] ids)
        {
            var list = new List<PdbChain>();
            foreach (var id in ids) list.Add(new PdbChain { Id = id });
            return list;
        }
    }

    public class BakedAOTests
    {
        [Test]
        public void IsolatedAtomHasNoOcclusion()
        {
            var pdb = PdbStructureTests.ParseText(
                PdbStructureTests.AtomLine("ATOM  ", 1, " CA ", "GLY", 'A', 1, new Vector3(0f, 0f, 0f), " C"));
            var ao = MoleculeRenderer.ComputeBakedAO(pdb);
            Assert.AreEqual(1, ao.Length);
            Assert.AreEqual(0f, ao[0], 1e-5f);
        }

        [Test]
        public void BuriedAtomDarkensMoreThanExposedOne()
        {
            var sb = new System.Text.StringBuilder();
            int serial = 1;
            // cluster of atoms packed around the origin
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                        sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "GLY", 'A', serial,
                            new Vector3(x * 3f, y * 3f, z * 3f), " C"));
            // a lone atom far away
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial, " CA ", "GLY", 'B', 1,
                new Vector3(500f, 0f, 0f), " C"));

            var pdb = PdbStructureTests.ParseText(sb.ToString());
            var ao = MoleculeRenderer.ComputeBakedAO(pdb);

            float centerOcclusion = ao[13]; // the (0,0,0) atom has 26 neighbors within 6 Å
            float loneOcclusion = ao[ao.Length - 1];
            Assert.AreEqual(0f, loneOcclusion, 1e-5f);
            Assert.Greater(centerOcclusion, 0.3f);
        }
    }

    public class SurfaceBuilderTests
    {
        [Test]
        public void BuildsFiniteColoredMeshForAtomCluster()
        {
            var sb = new System.Text.StringBuilder();
            int serial = 1;
            for (int x = 0; x < 3; x++)
                for (int y = 0; y < 3; y++)
                    for (int z = 0; z < 3; z++)
                        sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "GLY", 'A', serial,
                            new Vector3(x * 2.5f, y * 2.5f, z * 2.5f), " C"));
            var pdb = PdbStructureTests.ParseText(sb.ToString());

            var result = MolecularSurfaceBuilder.Build(pdb, 0.1f, new SurfaceBuildParams { CellSize = 0.5f });

            Assert.Greater(result.QuadCount, 0, "surface should contain quads");
            Assert.AreEqual(result.Positions.Length, result.Colors.Length);
            Assert.AreEqual(result.Positions.Length, result.Normals.Length);
            Assert.AreEqual(0, result.Triangles.Length % 6, "quads emit triangle pairs");

            foreach (var v in result.Positions)
                Assert.IsFalse(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z), "NaN in surface position");
            foreach (var c in result.Colors)
                Assert.AreEqual(255, c.a, "surface vertex colors must be opaque");

            // winding consistency: a convex-ish blob must face outward everywhere
            int inward = 0, outward = 0;
            var tris = result.Triangles;
            for (int t = 0; t < tris.Length; t += 3)
            {
                var a = result.Positions[tris[t]];
                var b = result.Positions[tris[t + 1]];
                var c = result.Positions[tris[t + 2]];
                var fn = Vector3.Cross(b - a, c - a);
                var mid = (a + b + c) / 3f;
                if (Vector3.Dot(fn, mid) > 0) outward++; else inward++;
            }
            Assert.Less(inward, outward / 20, "inward-facing triangles must be rare on a convex blob " +
                                             $"(inward={inward}, outward={outward})");
            Assert.AreEqual(0, result.SkippedDegenerateQuads, "no degenerate quads should be skipped");
        }

        [Test]
        public void ChainColorsDifferFromElementColors()
        {
            var sb = new System.Text.StringBuilder();
            int serial = 1;
            for (int x = 0; x < 3; x++)
                for (int y = 0; y < 3; y++)
                    for (int z = 0; z < 3; z++)
                    {
                        char chain = x == 0 ? 'A' : 'B';
                        sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "GLY", chain, serial,
                            new Vector3(x * 2.5f, y * 2.5f, z * 2.5f), " C"));
                    }
            var pdb = PdbStructureTests.ParseText(sb.ToString());

            var elements = MolecularSurfaceBuilder.Build(pdb, 0.1f,
                new SurfaceBuildParams { CellSize = 0.5f, UseChainColors = false });
            var chains = MolecularSurfaceBuilder.Build(pdb, 0.1f,
                new SurfaceBuildParams { CellSize = 0.5f, UseChainColors = true });

            Assert.AreEqual(elements.Positions.Length, chains.Positions.Length);
            bool anyDifference = false;
            for (int i = 0; i < elements.Colors.Length; i++)
                if (elements.Colors[i].r != chains.Colors[i].r ||
                    elements.Colors[i].g != chains.Colors[i].g ||
                    elements.Colors[i].b != chains.Colors[i].b)
                {
                    anyDifference = true;
                    break;
                }
            Assert.IsTrue(anyDifference, "chain colors should differ from CPK colors on a two-chain cluster");
        }

        [Test]
        public void MeshCreationProducesUsableMesh()
        {
            var sb = new System.Text.StringBuilder();
            int serial = 1;
            for (int x = 0; x < 3; x++)
                for (int y = 0; y < 3; y++)
                    for (int z = 0; z < 3; z++)
                        sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "GLY", 'A', serial,
                            new Vector3(x * 2.5f, y * 2.5f, z * 2.5f), " C"));
            var pdb = PdbStructureTests.ParseText(sb.ToString());
            var result = MolecularSurfaceBuilder.Build(pdb, 0.1f, new SurfaceBuildParams { CellSize = 0.5f });

            var mesh = MolecularSurfaceBuilder.CreateMesh(result, "test_surface");
            Assert.Greater(mesh.vertexCount, 0);
            Assert.Greater(mesh.bounds.size.magnitude, 0f);
            UnityEngine.Object.DestroyImmediate(mesh);
        }
    }
}

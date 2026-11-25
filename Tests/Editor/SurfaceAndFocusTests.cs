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

    public class SasaAccessibilityTests
    {
        [Test]
        public void IsolatedAtomIsFullyAccessible()
        {
            var pdb = PdbStructureTests.ParseText(
                PdbStructureTests.AtomLine("ATOM  ", 1, " CA ", "GLY", 'A', 1, new Vector3(0f, 0f, 0f), " C"));
            var access = MoleculeRenderer.ComputeAccessibility(pdb);
            Assert.AreEqual(1, access.Length);
            Assert.AreEqual(1f, access[0], 1e-5f);
        }

        [Test]
        public void ShellWrappedCenterIsBuried()
        {
            var sb = new System.Text.StringBuilder();
            int serial = 1;
            // 26-atom spherical shell (golden-spiral directions, 3.0 Å radius, C) around a
            // center atom: the shell's vdW spheres cover every probe-center direction, so
            // the wrapped atom reads fully buried. (A cubic lattice does NOT work here —
            // its body diagonals leave probe-wide channels.)
            const int shell = 26;
            const float goldenAngle = 2.39996323f;
            for (int k = 0; k < shell; k++)
            {
                float z = 1f - (2f * k + 1f) / shell;
                float r = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
                float phi = goldenAngle * k;
                var dir = new Vector3(r * Mathf.Cos(phi), r * Mathf.Sin(phi), z);
                sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "GLY", 'A', serial,
                    dir * 3.0f, " C"));
            }
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "GLY", 'A', serial,
                new Vector3(0f, 0f, 0f), " C")); // index 26 = wrapped center
            sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial, " CA ", "GLY", 'B', 1,
                new Vector3(500f, 0f, 0f), " C")); // a lone atom far away

            var pdb = PdbStructureTests.ParseText(sb.ToString());

            var access = MoleculeRenderer.ComputeAccessibility(pdb);

            Assert.AreEqual(0f, access[26], 0.02f);                  // probe cannot get through the shell
            Assert.AreEqual(1f, access[access.Length - 1], 1e-5f);   // lone atom fully exposed
        }

        [Test]
        public void PackedLatticeCenterIsBuried()
        {
            // regression: occluders must be probe-EXPANDED spheres — with bare vdW spheres
            // a densely packed 3×3×3 lattice (3.4 Å = C–C contact distance) still "leaks"
            // ~25% accessibility at its center, which real SASA contradicts
            var sb = new System.Text.StringBuilder();
            int serial = 1;
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                        sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "GLY", 'A', serial,
                            new Vector3(x * 3.4f, y * 3.4f, z * 3.4f), " C"));
            var pdb = PdbStructureTests.ParseText(sb.ToString());
            var access = MoleculeRenderer.ComputeAccessibility(pdb);
            Assert.AreEqual(0f, access[13], 0.02f); // (0,0,0): face caps of 57° cover the full sphere
        }

        [Test]
        public void BondedPairIsNotSwaddled()
        {
            // regression: occlusion must test the probe CENTER (surface point pushed out by
            // the probe) against bare vdW spheres — testing the surface point against
            // probe-expanded spheres reads every covalent bond (~1.5 Å) as full burial
            var pdb = PdbStructureTests.ParseText(
                PdbStructureTests.AtomLine("ATOM  ", 1, " N  ", "GLY", 'A', 1, new Vector3(0f, 0f, 0f), " N") + "\n"
                + PdbStructureTests.AtomLine("ATOM  ", 2, " CA ", "GLY", 'A', 2, new Vector3(1.46f, 0f, 0f), " C") + "\n");
            var access = MoleculeRenderer.ComputeAccessibility(pdb);
            Assert.Greater(access[0], 0.3f);
            Assert.Greater(access[1], 0.3f);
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

    public class SurfaceBurialTests
    {
        static Mesh BuildLatticeSurface(out PdbStructure pdb)
        {
            var sb = new System.Text.StringBuilder();
            int serial = 1;
            for (int x = 0; x < 3; x++)
                for (int y = 0; y < 3; y++)
                    for (int z = 0; z < 3; z++)
                        sb.AppendLine(PdbStructureTests.AtomLine("ATOM  ", serial++, " CA ", "GLY", 'A', serial,
                            new Vector3(x * 2.5f, y * 2.5f, z * 2.5f), " C"));
            pdb = PdbStructureTests.ParseText(sb.ToString());
            var result = MolecularSurfaceBuilder.Build(pdb, 0.1f, new SurfaceBuildParams { CellSize = 0.5f });
            return MolecularSurfaceBuilder.CreateMesh(result, "burial_test_surface");
        }

        [Test]
        public void SurfaceTakesTheBurialOfItsNearestAtom()
        {
            // SASA burial AO used to live in the atom buffers only, so in Surface mode the toggle
            // did nothing. Each surface vertex now takes the burial of its nearest atom; the
            // factor reaches the shader through a lookup texture, so the surface mesh asset is
            // never replaced or modified.
            PdbStructure pdb;
            var asset = BuildLatticeSurface(out pdb);
            var access = MoleculeRenderer.ComputeAccessibility(pdb);
            float minAccess = 1f, maxAccess = 0f;
            foreach (var a in access)
            {
                minAccess = Mathf.Min(minAccess, a);
                maxAccess = Mathf.Max(maxAccess, a);
            }
            Assert.Greater(maxAccess - minAccess, 0.1f, "the fixture needs both exposed and buried atoms");
            var baseColors = asset.colors32;

            var root = new GameObject("MoleculeTestRoot");
            var renderer = new MoleculeRenderer(root.transform, 0.1f);
            renderer.Load(pdb);
            renderer.SetSurfaceMesh(asset);
            var filter = root.transform.Find("Surface").GetComponent<MeshFilter>();

            // a viewer that does not show the surface never starts the lookup
            renderer.SasaAO = true;
            for (int i = 0; i < 20; i++) renderer.UpdateRender();
            Assert.IsNull(renderer.SurfaceBurial, "not in Surface mode: no surface burial work");

            renderer.Mode = MoleculeRenderer.RenderMode.Surface; // UpdateRender pumps background work in this mode
            Pump(renderer, () => renderer.SurfaceBurial != null);
            var burial = renderer.SurfaceBurial;
            Assert.IsNotNull(burial, "the lookup must land");
            Assert.AreSame(asset, filter.sharedMesh, "the asset itself stays the drawn mesh");
            Assert.AreEqual(asset.vertexCount, burial.Count, "every vertex carries a factor");

            var nearest = MoleculeRenderer.ComputeNearestAtoms(asset.vertices, pdb.BuildPosRadius(0.1f), 0.45f);
            int darkened = 0;
            for (int i = 0; i < burial.Count; i++)
            {
                float expected = nearest[i] >= 0 ? 1f - renderer.SasaStrength * (1f - access[nearest[i]]) : 1f;
                Assert.AreEqual(expected, burial[i], 1e-5f, $"vertex {i}");
                if (expected < 0.99f) darkened++;
            }
            Assert.Greater(darkened, 0, "some vertices must be darkened");
            CollectionAssert.AreEqual(baseColors, asset.colors32, "the asset's vertex colors are never modified");

            renderer.SasaStrength = 0f; // recolors from the cached lookup, no new lookup needed
            for (int i = 0; i < renderer.SurfaceBurial.Count; i++) Assert.AreEqual(1f, renderer.SurfaceBurial[i], 1e-6f, $"strength 0: vertex {i} is unshaded");

            renderer.SasaAO = false;
            Assert.IsNull(renderer.SurfaceBurial, "SASA AO off: no burial data");
            Assert.AreSame(asset, filter.sharedMesh);

            renderer.Dispose();
            UnityEngine.Object.DestroyImmediate(root);
            UnityEngine.Object.DestroyImmediate(asset);
        }

        [Test]
        public void NearestAtomLookupFindsTheClosestCentreOrNothing()
        {
            var atoms = new[]
            {
                new Vector4(0f, 0f, 0f, 0.17f), new Vector4(1f, 0f, 0f, 0.17f), new Vector4(0f, 5f, 0f, 0.17f),
            };
            var points = new[] { new Vector3(0.3f, 0f, 0f), new Vector3(0.9f, 0f, 0f), new Vector3(10f, 10f, 10f) };
            var nearest = MoleculeRenderer.ComputeNearestAtoms(points, atoms, 0.5f);

            Assert.AreEqual(0, nearest[0]);
            Assert.AreEqual(1, nearest[1]);
            Assert.AreEqual(-1, nearest[2], "outside the search radius: no atom");
            Assert.AreEqual(3, nearest.Length);
        }

        /// <summary>Drive UpdateRender until <paramref name="done"/> holds — the nearest-atom
        /// lookup runs on a worker thread and is adopted on the next pump.</summary>
        static void Pump(MoleculeRenderer renderer, System.Func<bool> done)
        {
            for (int i = 0; i < 5000 && !done(); i++)
            {
                renderer.UpdateRender();
                System.Threading.Thread.Sleep(1);
            }
        }
    }
}

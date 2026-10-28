// Molecular Viewer — cartoon (secondary-structure ribbon) mesh generation.
//
// Per chain: a Catmull-Rom spline through the CA trace is resampled and
// extruded with a rectangular cross-section whose orientation follows the
// carbonyl-O direction (peptide plane proxy) and whose profile follows the
// secondary structure: flat wide ribbon for helices, flat ribbon with an
// arrow tip for sheets (C-terminal end), near-square slim tube for coils.
// Output is a plain static mesh per chain — rendered with stock URP Lit
// (shadows, depth, SRP batcher all work for free).

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace MolecularViewer
{
    public static class CartoonMeshBuilder
    {
        public class ChainMesh
        {
            public PdbChain Chain;
            public Mesh Mesh;
        }

        const int kSubdiv = 5;           // spline samples per residue segment
        const float kMinSide = 1e-6f;

        // profiles in Å (multiplied by scale): helix flat & wide, sheet flat, coil tube-ish
        static void Profile(SecondaryStructure ss, out float width, out float thickness)
        {
            switch (ss)
            {
                case SecondaryStructure.Helix: width = 1.6f; thickness = 0.5f; break;
                case SecondaryStructure.Sheet: width = 1.8f; thickness = 0.4f; break;
                default: width = 0.9f; thickness = 0.9f; break;
            }
        }

        public static List<ChainMesh> Build(PdbStructure pdb, float scale)
        {
            var result = new List<ChainMesh>();
            foreach (var chain in pdb.Chains)
            {
                var mesh = BuildChain(pdb, chain, scale);
                if (mesh != null) result.Add(new ChainMesh { Chain = chain, Mesh = mesh });
            }
            return result;
        }

        /// <summary>Build the cartoon mesh for a single chain (null when the chain has < 3 CA residues).</summary>
        public static Mesh BuildChain(PdbStructure pdb, PdbChain chain, float scale)
        {
            // --- backbone gather (residues with a resolved CA atom, in sequence order)
            var ca = new List<Vector3>();
            var oDir = new List<Vector3>();       // carbonyl-O direction (O - CA), zero when unresolved
            var ss = new List<SecondaryStructure>();
            foreach (var r in chain.Residues)
            {
                if (r.CaAtom < 0) continue;
                var caPos = pdb.ScaledPosition(r.CaAtom, scale);
                var o = r.OAtom >= 0 ? pdb.ScaledPosition(r.OAtom, scale) - caPos : Vector3.zero;
                ca.Add(caPos);
                oDir.Add(o);
                ss.Add(r.SS);
            }
            int n = ca.Count;
            if (n < 3) return null;

            // --- spline resample
            int sampleCount = (n - 1) * kSubdiv + 1;
            var sPos = new Vector3[sampleCount];
            for (int seg = 0; seg < n - 1; seg++)
                for (int s = 0; s < kSubdiv; s++)
                    sPos[seg * kSubdiv + s] = CatmullRom(
                        ca[Mathf.Max(seg - 1, 0)], ca[seg], ca[seg + 1], ca[Mathf.Min(seg + 2, n - 1)],
                        s / (float)kSubdiv);
            sPos[sampleCount - 1] = ca[n - 1];

            // --- sheet runs (for arrow taper): per residue, the [start,end] of its sheet run
            var runStart = new int[n];
            var runEnd = new int[n];
            for (int i = 0; i < n; i++)
            {
                runStart[i] = i;
                while (runStart[i] > 0 && ss[runStart[i] - 1] == SecondaryStructure.Sheet) runStart[i]--;
                runEnd[i] = i;
                while (runEnd[i] < n - 1 && ss[runEnd[i] + 1] == SecondaryStructure.Sheet) runEnd[i]++;
            }

            // --- per-sample profile + tangent + side vector
            var sTan = new Vector3[sampleCount];
            var sSide = new Vector3[sampleCount];
            var sWidth = new float[sampleCount];
            var sThick = new float[sampleCount];

            for (int sIdx = 0; sIdx < sampleCount; sIdx++)
            {
                int seg = Mathf.Min(sIdx / kSubdiv, n - 2);
                float localT = (sIdx - seg * kSubdiv) / (float)kSubdiv;
                float rf = seg + localT;                    // continuous residue coordinate
                int residueIdx = Mathf.Clamp(Mathf.RoundToInt(rf), 0, n - 1);

                Profile(ss[residueIdx], out var width, out var thickness);
                if (ss[residueIdx] == SecondaryStructure.Sheet)
                {
                    // arrow: taper width to zero across the last two residues of the run
                    float taperProgress = (rf - (runEnd[residueIdx] - 2)) / 2f;
                    width *= Mathf.Clamp01(1f - taperProgress);
                    width = Mathf.Max(width, kMinSide);
                }
                sWidth[sIdx] = width * scale;
                sThick[sIdx] = thickness * scale;
            }

            for (int sIdx = 0; sIdx < sampleCount; sIdx++)
            {
                var next = sPos[Mathf.Min(sIdx + 1, sampleCount - 1)];
                var prev = sPos[Mathf.Max(sIdx - 1, 0)];
                sTan[sIdx] = (next - prev).sqrMagnitude > 1e-12f
                    ? (next - prev).normalized
                    : Vector3.right;
            }

            // side vectors from carbonyl O (projected ⊥ tangent), forward/backward filled
            Vector3 fallbackSide = Vector3.up;
            int lastValid = -1;
            for (int sIdx = 0; sIdx < sampleCount; sIdx++)
            {
                int seg = Mathf.Min(sIdx / kSubdiv, n - 2);
                float localT = (sIdx - seg * kSubdiv) / (float)kSubdiv;
                int residueIdx = localT < 0.5f ? seg : seg + 1;
                residueIdx = Mathf.Clamp(residueIdx, 0, n - 1);

                var raw = oDir[residueIdx];
                if (raw.sqrMagnitude > 1e-8f)
                {
                    var side = raw - sTan[sIdx] * Vector3.Dot(raw, sTan[sIdx]);
                    if (side.sqrMagnitude > 1e-8f)
                    {
                        sSide[sIdx] = side.normalized;
                        lastValid = sIdx;
                        continue;
                    }
                }
                if (lastValid < 0) fallbackSide = Vector3.Cross(sTan[sIdx], Vector3.right).sqrMagnitude > 1e-8f
                    ? Vector3.Cross(sTan[sIdx], Vector3.right).normalized
                    : Vector3.Cross(sTan[sIdx], Vector3.up).normalized;
            }
            // fill samples that never found an O
            Vector3 fill = lastValid >= 0 ? sSide[lastValid] : fallbackSide;
            for (int sIdx = 0; sIdx < sampleCount; sIdx++)
                if (sSide[sIdx] == Vector3.zero) sSide[sIdx] = Orthogonalize(fill, sTan[sIdx]);

            // smooth side vectors (2 passes) to suppress twist jitter, re-orthogonalize after
            for (int pass = 0; pass < 2; pass++)
            {
                var original = (Vector3[])sSide.Clone();
                for (int sIdx = 0; sIdx < sampleCount; sIdx++)
                {
                    var prev = original[Mathf.Max(sIdx - 1, 0)];
                    var next = original[Mathf.Min(sIdx + 1, sampleCount - 1)];
                    var blended = (prev + original[sIdx] * 2f + next).normalized;
                    sSide[sIdx] = Orthogonalize(blended, sTan[sIdx]);
                }
            }

            // --- extrude rectangular cross-section
            var verts = new Vector3[sampleCount * 4];
            for (int sIdx = 0; sIdx < sampleCount; sIdx++)
            {
                var tangent = sTan[sIdx];
                var side = sSide[sIdx];
                var binormal = Vector3.Cross(tangent, side).normalized;
                var p = sPos[sIdx];
                float hw = sWidth[sIdx] * 0.5f;
                float ht = sThick[sIdx] * 0.5f;
                // ring order: (+n,+b) (+n,-b) (-n,-b) (-n,+b)
                verts[sIdx * 4 + 0] = p + side * hw + binormal * ht;
                verts[sIdx * 4 + 1] = p + side * hw - binormal * ht;
                verts[sIdx * 4 + 2] = p - side * hw - binormal * ht;
                verts[sIdx * 4 + 3] = p - side * hw + binormal * ht;
            }

            var triangles = new List<int>((sampleCount - 1) * 24 + 24);
            for (int sIdx = 0; sIdx < sampleCount - 1; sIdx++)
            {
                var side = sSide[sIdx];
                var binormal = Vector3.Cross(sTan[sIdx], side).normalized;
                for (int k = 0; k < 4; k++)
                {
                    var outward = k == 0 ? side : k == 1 ? -binormal : k == 2 ? -side : binormal;
                    AddQuad(triangles, verts,
                        sIdx * 4 + k, sIdx * 4 + (k + 1) % 4,
                        (sIdx + 1) * 4 + (k + 1) % 4, (sIdx + 1) * 4 + k,
                        outward);
                }
            }
            // end caps
            AddQuad(triangles, verts, 0, 1, 2, 3, -sTan[0]);
            int last = (sampleCount - 1) * 4;
            AddQuad(triangles, verts, last + 0, last + 1, last + 2, last + 3, sTan[sampleCount - 1]);

            var mesh = new Mesh
            {
                name = $"Cartoon_{chain.Id}",
                indexFormat = sampleCount * 4 > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.vertices = verts;
            mesh.triangles = triangles.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Emit two triangles for quad (a,b,c,d) wound so its normal matches <paramref name="outward"/>.</summary>
        static void AddQuad(List<int> triangles, Vector3[] verts, int a, int b, int c, int d, Vector3 outward)
        {
            var faceNormal = Vector3.Cross(verts[b] - verts[a], verts[c] - verts[a]);
            if (Vector3.Dot(faceNormal, outward) >= 0f)
            {
                triangles.Add(a); triangles.Add(b); triangles.Add(c);
                triangles.Add(a); triangles.Add(c); triangles.Add(d);
            }
            else
            {
                triangles.Add(a); triangles.Add(c); triangles.Add(b);
                triangles.Add(a); triangles.Add(d); triangles.Add(c);
            }
        }

        static Vector3 Orthogonalize(Vector3 v, Vector3 tangent)
        {
            var ortho = v - tangent * Vector3.Dot(v, tangent);
            return ortho.sqrMagnitude > 1e-10f ? ortho.normalized : Vector3.up;
        }

        static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * (2f * p1
                           + (-p0 + p2) * t
                           + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2
                           + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }
    }
}

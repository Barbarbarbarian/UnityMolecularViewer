// Molecular Viewer — metaball-style molecular surface generation.
//
// Port of the validated Tools/PdbToObj surface pipeline: per-atom gaussian
// density field -> 3x3x3 box blur -> Surface Nets extraction -> outward
// orientation via density test -> connected-component filter -> Laplacian
// smoothing -> quad-derived normals. Vertex colors come from the dominant
// (argmax) atom of each source cell, keyed by element (CPK) or chain palette.
//
// Pure C#: safe to run on a background thread (Task.Run). Mesh creation is
// main-thread only (CreateMesh). Works in Å internally, outputs scene units.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace MolecularViewer
{
    public class SurfaceBuildParams
    {
        public float CellSize = 0.75f;          // Å per grid cell (smaller = finer/slower)
        public float IsoLevel = 0.223f;
        public int SmoothingIterations = 4;
        public int MinComponentQuads = 30;      // drop specks below this quad count
        public bool UseChainColors = false;     // false = CPK element colors
    }

    public class SurfaceBuildResult
    {
        public Vector3[] Positions;  // scene units, centered + scaled
        public Vector3[] Normals;
        public Color32[] Colors;
        public int[] Triangles;
        public int QuadCount;
        public int GridCells;
        public double BuildMs;
        public int SkippedDegenerateQuads; // diagnostics: should be ≈0
    }

    public static class MolecularSurfaceBuilder
    {
        /// <summary>Run the full pipeline. Synchronous and CPU-bound — call via Task.Run off the main thread.</summary>
        public static SurfaceBuildResult Build(PdbStructure pdb, float scale, SurfaceBuildParams p)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            p = p ?? new SurfaceBuildParams();
            var ctx = BuildField(pdb, p);

            var (vpos, vcol, quads, skippedDegenerate) = ExtractQuads(ctx);

            List<int[]> kept;
            var keepPos = new List<Vector3>();
            var keepCol = new List<Color32>();
            FilterComponents(vpos, vcol, quads, p.MinComponentQuads, keepPos, keepCol, kept = new List<int[]>());

            for (int i = 0; i < p.SmoothingIterations; i++)
                LaplacianStep(kept, keepPos);
            SmoothColors(kept, keepCol, Mathf.Max(6, p.SmoothingIterations + 2));

            var normals = ComputeNormals(kept, keepPos);
            var triangles = new int[kept.Count * 6];
            int t = 0;
            foreach (var q in kept)
            {
                triangles[t++] = q[0]; triangles[t++] = q[1]; triangles[t++] = q[2];
                triangles[t++] = q[0]; triangles[t++] = q[2]; triangles[t++] = q[3];
            }

            // to scene units: center + scale (normals are direction-only, unaffected)
            var center = pdb.Center;
            var positions = new Vector3[keepPos.Count];
            for (int i = 0; i < keepPos.Count; i++)
                positions[i] = (keepPos[i] - center) * scale;

            return new SurfaceBuildResult
            {
                Positions = positions,
                Normals = normals,
                Colors = keepCol.ToArray(),
                Triangles = triangles,
                QuadCount = kept.Count,
                GridCells = (int)((long)ctx.Nx * ctx.Ny * ctx.Nz),
                BuildMs = sw.Elapsed.TotalMilliseconds,
                SkippedDegenerateQuads = skippedDegenerate
            };
        }

        /// <summary>Main-thread mesh construction from a build result.</summary>
        public static Mesh CreateMesh(SurfaceBuildResult r, string name)
        {
            var mesh = new Mesh
            {
                name = name,
                indexFormat = r.Positions.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.vertices = r.Positions;
            mesh.normals = r.Normals;
            mesh.colors32 = r.Colors;
            mesh.triangles = r.Triangles;
            mesh.RecalculateBounds();
            return mesh;
        }

        // ------------------------------------------------------------------ stages

        private class FieldContext
        {
            public PdbStructure Pdb;
            public SurfaceBuildParams P;
            public int Nx, Ny, Nz;
            public float Cell, OriginX, OriginY, OriginZ; // grid origin (min - margin)
            public float[] Field;
            public int[] Argmax;

            public long Idx(int x, int y, int z) => x + (long)Nx * (y + (long)Ny * z);
            public float FAt(int x, int y, int z) => Field[Idx(x, y, z)];
            public float XAt(int x) => OriginX + x * Cell;
            public float YAt(int y) => OriginY + y * Cell;
            public float ZAt(int z) => OriginZ + z * Cell;

            public float DensityAt(float gx, float gy, float gz)
            {
                float fx = (gx - OriginX) / Cell, fy = (gy - OriginY) / Cell, fz = (gz - OriginZ) / Cell;
                int x0 = Mathf.Clamp((int)fx, 0, Nx - 1), y0 = Mathf.Clamp((int)fy, 0, Ny - 1), z0 = Mathf.Clamp((int)fz, 0, Nz - 1);
                int x1 = Mathf.Min(x0 + 1, Nx - 1), y1 = Mathf.Min(y0 + 1, Ny - 1), z1 = Mathf.Min(z0 + 1, Nz - 1);
                float tx = fx - x0, ty = fy - y0, tz = fz - z0;
                float acc = 0;
                acc += Field[Idx(x0, y0, z0)] * (1 - tx) * (1 - ty) * (1 - tz);
                acc += Field[Idx(x1, y0, z0)] * tx * (1 - ty) * (1 - tz);
                acc += Field[Idx(x0, y1, z0)] * (1 - tx) * ty * (1 - tz);
                acc += Field[Idx(x1, y1, z0)] * tx * ty * (1 - tz);
                acc += Field[Idx(x0, y0, z1)] * (1 - tx) * (1 - ty) * tz;
                acc += Field[Idx(x1, y0, z1)] * tx * (1 - ty) * tz;
                acc += Field[Idx(x0, y1, z1)] * (1 - tx) * ty * tz;
                acc += Field[Idx(x1, y1, z1)] * tx * ty * tz;
                return acc;
            }

            public Color32 ColorOfAtom(int ai)
            {
                var atom = Pdb.Atoms[ai];
                Color c = P.UseChainColors
                    ? PdbStructure.ChainPaletteColor(atom.ChainIndex)
                    : PdbElements.Table[atom.ElementId].Color;
                return new Color32((byte)(c.r * 255), (byte)(c.g * 255), (byte)(c.b * 255), 255);
            }
        }

        private static FieldContext BuildField(PdbStructure pdb, SurfaceBuildParams p)
        {
            // grid over atom bounds ± vdW radius, with margin
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            for (int i = 0; i < pdb.Atoms.Count; i++)
            {
                float r = PdbElements.Table[pdb.Atoms[i].ElementId].VdwRadius;
                var pos = pdb.Atoms[i].Position;
                minX = Mathf.Min(minX, pos.x - r); maxX = Mathf.Max(maxX, pos.x + r);
                minY = Mathf.Min(minY, pos.y - r); maxY = Mathf.Max(maxY, pos.y + r);
                minZ = Mathf.Min(minZ, pos.z - r); maxZ = Mathf.Max(maxZ, pos.z + r);
            }
            const float margin = 2.0f;
            var ctx = new FieldContext { Pdb = pdb, P = p, Cell = Mathf.Max(p.CellSize, 0.1f) };
            ctx.Nx = (int)Mathf.Ceil((maxX - minX + 2 * margin) / ctx.Cell) + 1;
            ctx.Ny = (int)Mathf.Ceil((maxY - minY + 2 * margin) / ctx.Cell) + 1;
            ctx.Nz = (int)Mathf.Ceil((maxZ - minZ + 2 * margin) / ctx.Cell) + 1;
            ctx.OriginX = minX - margin; ctx.OriginY = minY - margin; ctx.OriginZ = minZ - margin;

            var field = new float[(long)ctx.Nx * ctx.Ny * ctx.Nz];
            var argmax = new int[(long)ctx.Nx * ctx.Ny * ctx.Nz];
            var maxV = new float[(long)ctx.Nx * ctx.Ny * ctx.Nz];

            // gaussian splat (single-threaded: keeps argmax bookkeeping race-free)
            for (int ai = 0; ai < pdb.Atoms.Count; ai++)
            {
                var a = pdb.Atoms[ai];
                float r = PdbElements.Table[a.ElementId].VdwRadius;
                float cut = r * 2.6f;
                int x0 = Mathf.Max(0, (int)((a.Position.x - cut - ctx.OriginX) / ctx.Cell));
                int x1 = Mathf.Min(ctx.Nx - 1, (int)((a.Position.x + cut - ctx.OriginX) / ctx.Cell));
                int y0 = Mathf.Max(0, (int)((a.Position.y - cut - ctx.OriginY) / ctx.Cell));
                int y1 = Mathf.Min(ctx.Ny - 1, (int)((a.Position.y + cut - ctx.OriginY) / ctx.Cell));
                int z0 = Mathf.Max(0, (int)((a.Position.z - cut - ctx.OriginZ) / ctx.Cell));
                int z1 = Mathf.Min(ctx.Nz - 1, (int)((a.Position.z + cut - ctx.OriginZ) / ctx.Cell));
                float invR = 1f / r;
                for (int z = z0; z <= z1; z++)
                {
                    float dz = (ctx.ZAt(z) - a.Position.z) * invR;
                    for (int y = y0; y <= y1; y++)
                    {
                        float dy = (ctx.YAt(y) - a.Position.y) * invR;
                        for (int x = x0; x <= x1; x++)
                        {
                            float dx = (ctx.XAt(x) - a.Position.x) * invR;
                            float v = Mathf.Exp(-1.5f * (dx * dx + dy * dy + dz * dz));
                            long idx = ctx.Idx(x, y, z);
                            field[idx] += v;
                            if (v > maxV[idx]) { maxV[idx] = v; argmax[idx] = ai; }
                        }
                    }
                }
            }

            // 3x3x3 box blur: removes high-frequency alternation that creates ambiguous
            // faces (the main hole source in surface nets); output cells are disjoint → parallel
            var blurred = new float[field.Length];
            Parallel.For(0, ctx.Nz, z =>
            {
                for (int y = 0; y < ctx.Ny; y++)
                    for (int x = 0; x < ctx.Nx; x++)
                    {
                        float acc = 0; int cnt = 0;
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            int zz = Mathf.Clamp(z + dz, 0, ctx.Nz - 1);
                            for (int dy = -1; dy <= 1; dy++)
                            {
                                int yy = Mathf.Clamp(y + dy, 0, ctx.Ny - 1);
                                for (int dx = -1; dx <= 1; dx++)
                                {
                                    int xx = Mathf.Clamp(x + dx, 0, ctx.Nx - 1);
                                    acc += field[ctx.Idx(xx, yy, zz)]; cnt++;
                                }
                            }
                        }
                        blurred[ctx.Idx(x, y, z)] = acc / cnt;
                    }
            });

            ctx.Field = blurred;
            ctx.Argmax = argmax;
            return ctx;
        }

        private static readonly (int, int)[] kCubeEdges =
        {
            (0,1),(2,3),(4,5),(6,7),
            (0,2),(1,3),(4,6),(5,7),
            (0,4),(1,5),(2,6),(3,7)
        };

        private static (List<Vector3> vpos, List<Color32> vcol, List<int[]> quads, int skippedDegenerate) ExtractQuads(FieldContext ctx)
        {
            var p = ctx.P;
            var vpos = new List<Vector3>(1 << 16);
            var vcol = new List<Color32>(1 << 16);
            var quads = new List<int[]>(1 << 16);

            var cornerOff = new int[8, 3];
            for (int i = 0; i < 8; i++) { cornerOff[i, 0] = i & 1; cornerOff[i, 1] = (i >> 1) & 1; cornerOff[i, 2] = (i >> 2) & 1; }

            // per-cell crossing vertex (surface nets)
            var cellVert = new Dictionary<long, int>();
            for (int x = 0; x < ctx.Nx - 1; x++)
                for (int y = 0; y < ctx.Ny - 1; y++)
                    for (int z = 0; z < ctx.Nz - 1; z++)
                    {
                        bool any = false, all = true;
                        for (int i = 0; i < 8; i++)
                        {
                            bool ins = ctx.FAt(x + cornerOff[i, 0], y + cornerOff[i, 1], z + cornerOff[i, 2]) >= p.IsoLevel;
                            any |= ins; all &= ins;
                        }
                        if (!any || all) continue;

                        float sumX = 0, sumY = 0, sumZ = 0; int cross = 0;
                        foreach (var (c0, c1) in kCubeEdges)
                        {
                            bool in0 = ctx.FAt(x + cornerOff[c0, 0], y + cornerOff[c0, 1], z + cornerOff[c0, 2]) >= p.IsoLevel;
                            bool in1 = ctx.FAt(x + cornerOff[c1, 0], y + cornerOff[c1, 1], z + cornerOff[c1, 2]) >= p.IsoLevel;
                            if (in0 == in1) continue;
                            float f0 = ctx.FAt(x + cornerOff[c0, 0], y + cornerOff[c0, 1], z + cornerOff[c0, 2]);
                            float f1 = ctx.FAt(x + cornerOff[c1, 0], y + cornerOff[c1, 1], z + cornerOff[c1, 2]);
                            float t = (p.IsoLevel - f0) / (f1 - f0);
                            sumX += cornerOff[c0, 0] + t * (cornerOff[c1, 0] - cornerOff[c0, 0]);
                            sumY += cornerOff[c0, 1] + t * (cornerOff[c1, 1] - cornerOff[c0, 1]);
                            sumZ += cornerOff[c0, 2] + t * (cornerOff[c1, 2] - cornerOff[c0, 2]);
                            cross++;
                        }
                        if (cross == 0) continue;
                        long cellKey = ctx.Idx(x, y, z);
                        cellVert[cellKey] = vpos.Count;
                        vpos.Add(new Vector3(
                            ctx.OriginX + (x + sumX / cross) * ctx.Cell,
                            ctx.OriginY + (y + sumY / cross) * ctx.Cell,
                            ctx.OriginZ + (z + sumZ / cross) * ctx.Cell));
                        int src = ctx.Argmax[cellKey];
                        vcol.Add(src >= 0 ? ctx.ColorOfAtom(src) : new Color32(217, 217, 217, 255));
                    }

            // shared grid-corner vertices make the quad mesh watertight
            var globalVert = new Dictionary<long, int>();
            int VertAt(int x, int y, int z, long sourceCell)
            {
                x = Mathf.Clamp(x, 0, ctx.Nx - 1); y = Mathf.Clamp(y, 0, ctx.Ny - 1); z = Mathf.Clamp(z, 0, ctx.Nz - 1);
                long key = ctx.Idx(x, y, z);
                if (globalVert.TryGetValue(key, out int id)) return id;
                Vector3 pos;
                Color32 col;
                if (cellVert.TryGetValue(key, out int vid)) { pos = vpos[vid]; col = vcol[vid]; }
                else
                {
                    pos = new Vector3(ctx.XAt(x), ctx.YAt(y), ctx.ZAt(z));
                    int src = ctx.Argmax[sourceCell];
                    col = src >= 0 ? ctx.ColorOfAtom(src) : new Color32(217, 217, 217, 255);
                }
                globalVert[key] = vpos.Count;
                vpos.Add(pos);
                vcol.Add(col);
                return vpos.Count - 1;
            }

            // outward density test offset: must span >1 grid cell to give a reliable
            // gradient signal (0.6 Å was tuned for PdbToObj's 0.5 Å grid)
            float EPS = Mathf.Max(0.6f, ctx.Cell * 1.2f);
            int currentAxis = -1;
            int skippedDegenerate = 0;
            void AddQuad(int a, int b, int c, int d)
            {
                // orient so the normal points toward LOWER density (outside)
                var A = vpos[a]; var C = vpos[c];
                var n = Vector3.Cross(C - A, vpos[d] - vpos[b]);
                if (n.sqrMagnitude < 1e-12f) { skippedDegenerate++; return; }
                n = n.normalized; // PdbToObj normalizes before the ±EPS density test —
                                  // an unnormalized n makes the offset ~0 on sliver quads
                                  // and the orientation coin-flips
                var center = (A + C) * 0.5f;
                float dPlus = ctx.DensityAt(center.x + n.x * EPS, center.y + n.y * EPS, center.z + n.z * EPS);
                float dMinus = ctx.DensityAt(center.x - n.x * EPS, center.y - n.y * EPS, center.z - n.z * EPS);
                // flip = reverse the whole ring (a,d,c,b); swapping b/c alone yields a
                // bowtie where only one of the two triangles flips — the other keeps its
                // original winding and shows a hole (latent in PdbToObj, masked there by
                // double-sided materials)
                if (dPlus > dMinus) quads.Add(new[] { a, d, c, b });
                else quads.Add(new[] { a, b, c, d });
            }

            currentAxis = 0;
            EmitEdgeQuads(ctx, VertAt, AddQuad, 0);
            currentAxis = 1;
            EmitEdgeQuads(ctx, VertAt, AddQuad, 1);
            currentAxis = 2;
            EmitEdgeQuads(ctx, VertAt, AddQuad, 2);
            return (vpos, vcol, quads, skippedDegenerate);
        }

        /// <summary>axis: 0 = x-aligned edges, 1 = y, 2 = z (offsets chosen to avoid double-emission).</summary>
        private static void EmitEdgeQuads(FieldContext ctx, Func<int, int, int, long, int> vertAt,
            Action<int, int, int, int> addQuad, int axis)
        {
            var p = ctx.P;
            for (int a = 0; a < ctx.Nx - 1; a++)
                for (int b = 0; b < ctx.Ny - 1; b++)
                    for (int c = 0; c < ctx.Nz - 1; c++)
                    {
                        int x, y, z;
                        if (axis == 0) { x = a; y = b == 0 ? 1 : b; z = c == 0 ? 1 : c; if (b == 0 || c == 0) continue; }
                        else if (axis == 1) { x = a == 0 ? 1 : a; y = b; z = c == 0 ? 1 : c; if (a == 0 || c == 0) continue; }
                        else { x = a == 0 ? 1 : a; y = b == 0 ? 1 : b; z = c; if (a == 0 || b == 0) continue; }

                        bool in0, in1;
                        int va, vb, vc, vd;
                        long src = ctx.Idx(x, y, z);
                        if (axis == 0)
                        {
                            in0 = ctx.FAt(x, y, z) >= p.IsoLevel; in1 = ctx.FAt(x + 1, y, z) >= p.IsoLevel;
                            if (in0 == in1) continue;
                            va = vertAt(x, y - 1, z - 1, src); vb = vertAt(x, y, z - 1, src);
                            vc = vertAt(x, y, z, src); vd = vertAt(x, y - 1, z, src);
                        }
                        else if (axis == 1)
                        {
                            in0 = ctx.FAt(x, y, z) >= p.IsoLevel; in1 = ctx.FAt(x, y + 1, z) >= p.IsoLevel;
                            if (in0 == in1) continue;
                            va = vertAt(x - 1, y, z - 1, src); vb = vertAt(x, y, z - 1, src);
                            vc = vertAt(x, y, z, src); vd = vertAt(x - 1, y, z, src);
                        }
                        else
                        {
                            in0 = ctx.FAt(x, y, z) >= p.IsoLevel; in1 = ctx.FAt(x, y, z + 1) >= p.IsoLevel;
                            if (in0 == in1) continue;
                            va = vertAt(x - 1, y - 1, z, src); vb = vertAt(x, y - 1, z, src);
                            vc = vertAt(x, y, z, src); vd = vertAt(x - 1, y, z, src);
                        }
                        if (in0) addQuad(va, vb, vc, vd); else addQuad(va, vd, vc, vb);
                    }
        }

        private static void FilterComponents(List<Vector3> vpos, List<Color32> vcol, List<int[]> quads,
            int minComponentQuads, List<Vector3> keepPos, List<Color32> keepCol, List<int[]> kept)
        {
            // union-find over quad vertex connectivity
            var uf = new int[vpos.Count];
            for (int i = 0; i < uf.Length; i++) uf[i] = i;
            int Find(int x) { while (uf[x] != x) { uf[x] = uf[uf[x]]; x = uf[x]; } return x; }
            foreach (var q in quads)
                for (int k = 1; k < 4; k++)
                {
                    int ra = Find(q[0]), rb = Find(q[k]);
                    if (ra != rb) uf[ra] = rb;
                }
            var rootCount = new Dictionary<int, int>();
            foreach (var q in quads)
            {
                int r = Find(q[0]);
                rootCount.TryGetValue(r, out int cnt);
                rootCount[r] = cnt + 1;
            }

            var remap = new int[vpos.Count];
            Array.Fill(remap, -1);
            foreach (var q in quads)
            {
                if (rootCount[Find(q[0])] < minComponentQuads) continue;
                var mapped = new int[4];
                for (int k = 0; k < 4; k++)
                {
                    int old = q[k];
                    if (remap[old] < 0)
                    {
                        remap[old] = keepPos.Count;
                        keepPos.Add(vpos[old]);
                        keepCol.Add(vcol[old]);
                    }
                    mapped[k] = remap[old];
                }
                kept.Add(mapped);
            }
        }

        /// <summary>CSR adjacency over quad edges (shared by position and color smoothing).</summary>
        private static (int[] adjStart, int[] adjData) BuildAdjacency(List<int[]> kept, int vertexCount)
        {
            var deg = new int[vertexCount];
            foreach (var q in kept)
                for (int k = 0; k < 4; k++)
                {
                    deg[q[k]]++; deg[q[(k + 1) % 4]]++;
                }
            var adjStart = new int[vertexCount + 1];
            for (int i = 0; i < vertexCount; i++) adjStart[i + 1] = adjStart[i] + deg[i];
            var adjData = new int[adjStart[vertexCount]];
            var cursor = (int[])adjStart.Clone();
            foreach (var q in kept)
                for (int k = 0; k < 4; k++)
                {
                    int a = q[k], b = q[(k + 1) % 4];
                    adjData[cursor[a]++] = b;
                    adjData[cursor[b]++] = a;
                }
            return (adjStart, adjData);
        }

        private static void LaplacianStep(List<int[]> kept, List<Vector3> positions)
        {
            var (adjStart, adjData) = BuildAdjacency(kept, positions.Count);

            var smoothed = new Vector3[positions.Count];
            for (int v = 0; v < positions.Count; v++)
            {
                int d = adjStart[v + 1] - adjStart[v];
                if (d == 0) { smoothed[v] = positions[v]; continue; }
                var sum = Vector3.zero;
                for (int a = adjStart[v]; a < adjStart[v + 1]; a++)
                    sum += positions[adjData[a]];
                smoothed[v] = positions[v] * 0.5f + (sum / d) * 0.5f;
            }
            for (int v = 0; v < positions.Count; v++) positions[v] = smoothed[v];
        }

        /// <summary>Laplacian smoothing on vertex colors — removes the per-vertex
        /// argmax-atom speckle so surface patches read as smooth element/chain regions.</summary>
        private static void SmoothColors(List<int[]> kept, List<Color32> colors, int iterations)
        {
            var (adjStart, adjData) = BuildAdjacency(kept, colors.Count);
            var rgb = new Vector3[colors.Count];
            for (int i = 0; i < colors.Count; i++)
                rgb[i] = new Vector3(colors[i].r, colors[i].g, colors[i].b);

            for (int it = 0; it < iterations; it++)
            {
                var acc = new Vector3[colors.Count];
                for (int v = 0; v < colors.Count; v++)
                {
                    int d = adjStart[v + 1] - adjStart[v];
                    if (d == 0) { acc[v] = rgb[v]; continue; }
                    var sum = Vector3.zero;
                    for (int a = adjStart[v]; a < adjStart[v + 1]; a++)
                        sum += rgb[adjData[a]];
                    acc[v] = rgb[v] * 0.35f + (sum / d) * 0.65f;
                }
                for (int v = 0; v < colors.Count; v++) rgb[v] = acc[v];
            }

            for (int i = 0; i < colors.Count; i++)
                colors[i] = new Color32(
                    (byte)Mathf.Clamp(rgb[i].x, 0f, 255f),
                    (byte)Mathf.Clamp(rgb[i].y, 0f, 255f),
                    (byte)Mathf.Clamp(rgb[i].z, 0f, 255f), 255);
        }

        private static Vector3[] ComputeNormals(List<int[]> kept, List<Vector3> positions)
        {
            var normals = new Vector3[positions.Count];
            foreach (var q in kept)
            {
                var a = positions[q[0]]; var b = positions[q[1]]; var c = positions[q[2]]; var d = positions[q[3]];
                // two-diagonal cross product = quad face normal (Newell-ish, robust for planar quads)
                var fn = Vector3.Cross(c - a, d - b);
                normals[q[0]] += fn; normals[q[1]] += fn; normals[q[2]] += fn; normals[q[3]] += fn;
            }
            for (int i = 0; i < normals.Length; i++)
                normals[i] = normals[i].sqrMagnitude > 1e-20f ? normals[i].normalized : Vector3.up;
            return normals;
        }
    }
}

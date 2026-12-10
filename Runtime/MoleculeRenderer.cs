// Molecular Viewer — high-level renderer facade. Builds a per-subunit GameObject
// hierarchy (named from COMPND, e.g. "alpha_A") that owns its atom batch and
// cartoon mesh, so animated subunits (ATP synthase rotor, ...) move their atoms.
// Exposes representation / color mode / per-chain alpha switching.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace MolecularViewer
{
    public class MoleculeRenderer : IDisposable
    {
        public enum RenderMode { Spacefill, Cartoon, Surface }
        public enum ColorMode { Element, Chain }

        const string ImpostorShaderName = "MolecularViewer/AtomImpostor";
        const string ImpostorTransparentShaderName = "MolecularViewer/AtomImpostorTransparent";
        const string SurfaceShaderName = "MolecularViewer/SurfaceLit";
        const string SurfaceTransparentShaderName = "MolecularViewer/SurfaceLitTransparent";
        const string LitShaderName = "Universal Render Pipeline/Lit";

        class Subunit
        {
            public GameObject GameObject;
            public int ChainIndex;
            public char ChainId;
            public AtomImpostorBatch Atoms;      // null when the chain has no atoms
            public bool Transparent;             // effective alpha < 1
            public GameObject CartoonGo;         // per-chain ribbon mesh node
            public SubunitDisplay Display;       // per-subunit overrides (mode/alpha)
            public Bounds LocalBounds;           // molecule-local, scene units
            public List<int> AtomIndices;        // indices into PdbStructure.Atoms
            public Vector4[] PosRadius;          // cached molecule-local atom data

            /// <summary>Resolve the representation this subunit renders with. Explicit
            /// mapping — the two enums share values but NOT semantics (ModeOverride has
            /// no Surface; numeric casts would map Cartoon→Surface).</summary>
            public RenderMode EffectiveMode(RenderMode viewerMode)
            {
                if (Display == null || Display.modeOverride == SubunitDisplay.ModeOverride.UseViewer)
                    return viewerMode;
                return Display.modeOverride == SubunitDisplay.ModeOverride.Spacefill
                    ? RenderMode.Spacefill
                    : RenderMode.Cartoon;
            }

            /// <summary>Resolve the opacity: explicit override wins over the viewer-level chain alpha.</summary>
            public float EffectiveAlpha(float viewerChainAlpha)
                => Display != null && Display.alphaOverride >= 0f
                    ? Display.alphaOverride
                    : viewerChainAlpha;
        }

        readonly Transform _root;
        readonly float _scale;

        PdbStructure _pdb;
        readonly List<Subunit> _subunits = new List<Subunit>();
        readonly Dictionary<int, Subunit> _subunitByChainIndex = new Dictionary<int, Subunit>();
        readonly List<(GameObject go, Material material, int chainIndex)> _cartoonParts =
            new List<(GameObject, Material, int)>();
        GameObject _surfaceObject;
        Mesh _surfaceMeshAsset;      // the assigned asset — only its vertex positions are read, it is never modified
        int[] _surfaceNearestAtom;   // per surface vertex: index into PdbStructure.Atoms (-1 = no atom within reach)
        Task<(int generation, int[] nearest)> _surfaceNearestTask; // background lookup for the current surface
        int _surfaceGeneration;       // bumped when the surface or structure changes — discards stale lookups
        float[] _surfaceBurial;      // per surface vertex: color multiplier from SASA burial AO (1 = exposed)
        Texture2D _burialTexture;    // the same, one byte per vertex, indexed by vertex id in the surface shader
        readonly MaterialPropertyBlock _surfaceProps = new MaterialPropertyBlock();
        const int BurialTextureWidth = 1024;
        readonly List<Material> _ownedMaterials = new List<Material>();
        Material _impostorOpaque;
        Material _impostorTransparent;
        readonly List<(Subunit sub, Bounds bounds, float dist)> _transparentScratch = new List<(Subunit, Bounds, float)>();

        float[] _chainAlpha = Array.Empty<float>();
        float[] _accessibility = Array.Empty<float>(); // per-atom Shrake-Rupley solvent access [0,1]
        Vector4[] _baseColors = Array.Empty<Vector4>();
        Bounds _localBounds; // molecule-local (root space): atom centres, centred on the origin

        bool _sasaAO;
        float _sasaProbe = 1.4f;
        float _sasaStrength = 0.35f;
        Task<(int generation, float[] access)> _sasaTask;
        int _sasaBakeGeneration;
        float _surfaceAlpha = 1f;
        RenderMode _mode = RenderMode.Spacefill;
        ColorMode _coloring = ColorMode.Element;
        readonly Dictionary<char, (int mode, float alpha)> _overrideRecords = new Dictionary<char, (int, float)>();
        readonly Dictionary<char, HashSet<int>> _highlightResidues = new Dictionary<char, HashSet<int>>();
        readonly Dictionary<char, Color> _highlightTints = new Dictionary<char, Color>();
        float _highlightDim = 0.35f;
        bool _atomShadows = true;

        public bool IsLoaded { get; private set; }
        public PdbStructure Structure => _pdb;
        /// <summary>World-space bounds of the whole structure, following the molecule root's
        /// CURRENT transform (position, rotation, scale) — computed on demand, because the root
        /// may be moved after Load. (It used to be a snapshot centred on the world origin, so
        /// camera auto-fit framed empty space once a viewer sat away from the origin.)</summary>
        public Bounds WorldBounds => TransformBounds(_localBounds, _root.localToWorldMatrix);
        public int SubunitCount => _subunits.Count;
        /// <summary>True while at least one chain carries residue highlights
        /// (see <see cref="SetResidueHighlights"/>).</summary>
        public bool HasResidueHighlights => _highlightResidues.Count > 0;

        public RenderMode Mode
        {
            get => _mode;
            set { _mode = value; ApplyMode(); }
        }

        public ColorMode Coloring
        {
            get => _coloring;
            set { _coloring = value; ApplyColors(); }
        }

        /// <summary>SASA burial AO: darken atoms a water probe cannot reach (Shrake-Rupley).
        /// The physically-defined counterpart to URP SSAO, which handles crevice shading.</summary>
        public bool SasaAO
        {
            get => _sasaAO;
            set { _sasaAO = value; ApplyColors(); }
        }

        /// <summary>How strongly fully-buried atoms (solvent access 0) darken. Recolors only —
        /// accessibility is strength-independent, so the slider never triggers a rebake.</summary>
        public float SasaStrength
        {
            get => _sasaStrength;
            set { _sasaStrength = Mathf.Clamp01(value); ApplyColors(); }
        }

        /// <summary>Whether solid atoms cast shadows — onto each other and onto whatever
        /// lies behind them — for the lights that cast in the scene. Off saves the shadow
        /// pass for large structures on weak GPUs. Faded chains never cast (a shell that
        /// shaded the payload it reveals would defeat it); all atoms keep receiving.</summary>
        public bool AtomShadows
        {
            get => _atomShadows;
            set => _atomShadows = value;
        }

        /// <summary>Water probe radius (Å) for the accessibility bake. 1.4 ≈ water, the
        /// standard. Changing it rebakes — synchronously for small structures, on a worker
        /// thread for large ones (results swap in a few frames later, latest request wins).</summary>
        public void SetSasaProbeRadius(float probe)
        {
            probe = Mathf.Clamp(probe, 0f, 5f);
            if (Mathf.Approximately(probe, _sasaProbe)) return;
            _sasaProbe = probe;
            RebakeAccessibility();
        }

        /// <summary>Alpha for the surface mesh (< 1 switches to the transparent variant).</summary>
        public float SurfaceAlpha
        {
            get => _surfaceAlpha;
            set { _surfaceAlpha = Mathf.Clamp01(value); ApplySurfaceMaterial(); }
        }

        public MoleculeRenderer(Transform root, float scale = 0.1f)
        {
            _root = root;
            _scale = scale;
        }

        /// <summary>Subunit GameObject by chain id (the hierarchy entry point for
        /// animation scripts), or null.</summary>
        public GameObject GetSubunit(char chainId)
        {
            foreach (var sub in _subunits)
                if (sub.ChainId == chainId) return sub.GameObject;
            return null;
        }

        /// <summary>Build all render data. Replaces any previously loaded structure.
        /// <paramref name="subunitOverrides"/> (chainId → (modeOverride as int, alphaOverride))
        /// restores per-subunit display settings after rebuilds.</summary>
        public void Load(PdbStructure pdb, IReadOnlyList<(char chainId, int mode, float alpha)> subunitOverrides = null)
        {
            Cleanup();
            _pdb = pdb;
            _overrideRecords.Clear();
            if (subunitOverrides != null)
                foreach (var rec in subunitOverrides)
                    _overrideRecords[rec.chainId] = (rec.mode, rec.alpha);

            var extents = pdb.Bounds.extents * _scale;
            _localBounds = new Bounds(Vector3.zero, extents * 2f + Vector3.one * 0.001f);

            _chainAlpha = new float[pdb.Chains.Count];
            Array.Fill(_chainAlpha, 1f);
            RebakeAccessibility();

            _impostorOpaque = CreateMaterial(ImpostorShaderName);
            _impostorTransparent = CreateMaterial(ImpostorTransparentShaderName);
            _baseColors = _coloring == ColorMode.Element ? pdb.BuildElementColors() : pdb.BuildChainColors();

            BuildSubunits();
            IsLoaded = true;
            ApplyMode();
            ApplyColors();
        }

        void BuildSubunits()
        {
            // tear down leftovers from a previous live instance (edit-mode domain
            // reloads keep scene objects alive across the rebuild)
            DestroyObject(_root.Find("Subunits")?.gameObject);

            var subunitsRoot = new GameObject("Subunits");
            subunitsRoot.transform.SetParent(_root, false);
            subunitsRoot.hideFlags = HideFlags.DontSave; // never serialize generated nodes into the scene

            var posRadius = _pdb.BuildPosRadius(_scale);

            for (int chainIndex = 0; chainIndex < _pdb.Chains.Count; chainIndex++)
            {
                var chain = _pdb.Chains[chainIndex];

                var atomIndices = new List<int>();
                var subPos = new List<Vector4>();
                var subCol = new List<Vector4>();
                for (int i = 0; i < _pdb.Atoms.Count; i++)
                {
                    if (_pdb.Atoms[i].ChainIndex != chainIndex) continue;
                    atomIndices.Add(i);
                    subPos.Add(posRadius[i]);
                    subCol.Add(_baseColors[i]);
                }

                var go = new GameObject(chain.DisplayName());
                go.transform.SetParent(subunitsRoot.transform, false);
                var display = go.AddComponent<SubunitDisplay>();
                if (_overrideRecords.TryGetValue(chain.Id, out var rec))
                {
                    display.modeOverride = (SubunitDisplay.ModeOverride)rec.mode;
                    display.alphaOverride = rec.alpha;
                }

                var sub = new Subunit
                {
                    GameObject = go,
                    ChainIndex = chainIndex,
                    ChainId = chain.Id,
                    AtomIndices = atomIndices,
                    PosRadius = subPos.ToArray(),
                    Display = display,
                };
                if (atomIndices.Count > 0)
                {
                    var colArray = subCol.ToArray();
                    sub.LocalBounds = BuildLocalBounds(subPos);
                    sub.Atoms = new AtomImpostorBatch();
                    sub.Atoms.SetData(sub.PosRadius, colArray, sub.LocalBounds);
                }
                _subunits.Add(sub);
                _subunitByChainIndex[chainIndex] = sub;

                BuildCartoonForChain(chainIndex, chain, go);
            }
        }

        static Bounds BuildLocalBounds(IList<Vector4> posRadius)
        {
            var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            foreach (var p in posRadius)
            {
                min = Vector3.Min(min, new Vector3(p.x - p.w, p.y - p.w, p.z - p.w));
                max = Vector3.Max(max, new Vector3(p.x + p.w, p.y + p.w, p.z + p.w));
            }
            if (posRadius.Count == 0) return new Bounds(Vector3.zero, Vector3.one * 0.001f);
            return new Bounds((min + max) * 0.5f, max - min);
        }

        void BuildCartoonForChain(int chainIndex, PdbChain chain, GameObject subunitGo)
        {
            var litShader = Shader.Find(LitShaderName);
            if (litShader == null)
            {
                Debug.LogError($"[MolecularViewer] Shader '{LitShaderName}' not found — is the URP package installed?");
                return;
            }
            var mesh = CartoonMeshBuilder.BuildChain(_pdb, chain, _scale);
            if (mesh == null) return;

            var go = new GameObject("Cartoon");
            go.transform.SetParent(subunitGo.transform, false);
            go.hideFlags = HideFlags.DontSave;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            var material = new Material(litShader);
            renderer.sharedMaterial = material;
            var sub = _subunitByChainIndex[chainIndex];
            sub.CartoonGo = go;
            _cartoonParts.Add((go, material, chainIndex));
        }

        /// <summary>Attach a surface mesh generated by <see cref="MolecularSurfaceBuilder"/>
        /// (vertex colors baked). The surface is one merged mesh parented to the molecule
        /// root — it does not follow per-subunit animation (by-subunit surface split is a
        /// planned refinement).</summary>
        public void SetSurfaceMesh(Mesh mesh)
        {
            if (_surfaceObject != null)
            {
                DestroyObject(_surfaceObject);
                _surfaceObject = null;
            }
            DestroyObject(_root.Find("Surface")?.gameObject); // stale rebuild leftover
            ReleaseSurfaceBurial();
            _surfaceNearestAtom = null;
            _surfaceNearestTask = null;
            _surfaceGeneration++;
            _surfaceMeshAsset = mesh;
            if (mesh == null || _pdb == null) return;

            if (!mesh.isReadable)
            {
                // the nearest-atom lookup needs the CPU-side vertex positions
                Debug.LogWarning("[MolecularViewer] Surface mesh is not readable — SASA burial AO is disabled for it "
                                 + "(enable Read/Write on the mesh asset).");
            }

            _surfaceObject = new GameObject("Surface");
            _surfaceObject.transform.SetParent(_root, false);
            _surfaceObject.hideFlags = HideFlags.DontSave;
            _surfaceObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = _surfaceObject.AddComponent<MeshRenderer>();
            var material = CreateMaterial(_surfaceAlpha < 0.999f ? SurfaceTransparentShaderName : SurfaceShaderName);
            material.SetFloat("_Alpha", _surfaceAlpha);
            renderer.sharedMaterial = material;
            _surfaceObject.SetActive(_mode == RenderMode.Surface && IsLoaded);
            if (IsLoaded) ApplySurfaceBurial();
        }

        /// <summary>Per-chain opacity: chains named in <paramref name="opaqueChainIds"/> stay
        /// opaque, all others fade to <paramref name="othersAlpha"/>. Empty string = all opaque.</summary>
        public void SetChainFocus(string opaqueChainIds, float othersAlpha)
        {
            if (_pdb == null) return;
            _chainAlpha = ComputeChainAlphas(opaqueChainIds, othersAlpha, _pdb.Chains);
            ApplyColors();
        }

        public void ResetChainAlphas() => SetChainFocus("", 1f);

        /// <summary>Pure helper (unit-tested): every chain gets <paramref name="othersAlpha"/>,
        /// then chains whose id appears in the comma-separated list are raised to 1.
        /// shellAlpha is therefore a global transparency slider; opaqueChains picks the
        /// chains that stay solid (focus mode). Empty list = uniform X-ray at othersAlpha.</summary>
        public static float[] ComputeChainAlphas(string opaqueChainIds, float othersAlpha, List<PdbChain> chains)
        {
            var alphas = new float[chains.Count];
            Array.Fill(alphas, othersAlpha);
            if (opaqueChainIds.Length == 0) return alphas;

            foreach (var part in opaqueChainIds.Split(','))
            {
                var id = part.Trim();
                if (id.Length != 1) continue;
                for (int i = 0; i < chains.Count; i++)
                    if (chains[i].Id == id[0]) alphas[i] = 1f;
            }
            return alphas;
        }

        /// <summary>Replace all atom positions from a trajectory frame. The incoming array
        /// is indexed by the source file's atom serial (trajectory order, may include
        /// waters the parser skipped); structure atoms map in via <see cref="PdbAtom.Serial"/>.
        /// Per-subunit buffers re-upload; radii/colors unchanged; per-subunit transforms
        /// still apply. Cartoon/surface geometry is not updated.</summary>
        public void SetAtomPositions(Vector3[] positionsAngstrom)
        {
            if (!IsLoaded || _pdb == null) return;
            foreach (var sub in _subunits)
            {
                if (sub.Atoms == null) continue;
                for (int k = 0; k < sub.AtomIndices.Count; k++)
                {
                    var atom = _pdb.Atoms[sub.AtomIndices[k]];
                    if (atom.Serial < 1 || atom.Serial > positionsAngstrom.Length) return; // mapping out of range
                    var p = (positionsAngstrom[atom.Serial - 1] - _pdb.Center) * _scale;
                    sub.PosRadius[k] = new Vector4(p.x, p.y, p.z, sub.PosRadius[k].w);
                }
                sub.LocalBounds = BuildLocalBounds(sub.PosRadius);
                sub.Atoms.SetPositions(sub.PosRadius, sub.LocalBounds);
            }
        }

        /// <summary>Shrake-Rupley solvent accessibility, per atom in [0,1] — the fraction of
        /// sphere directions on which a probe sphere (default 1.4 Å ≈ water) rolling over
        /// the atom stays clash-free: the probe center sits at c_i + (r_i + probe)·d and
        /// direction d is occluded when that center comes within r_j + probe of any neighbor
        /// c_j (the probe sphere overlaps neighbor j). Points on the EXTENDED sphere against
        /// EXPANDED neighbors is the standard SR formulation — bare-vdW occluders leave
        /// packed protein interiors ~25% "accessible", expanded occluders without the
        /// center offset swaddle covalent bonds (~1.5 Å) into full burial; both are wrong.
        /// 0 = fully buried, 1 = fully exposed; atoms lining reachable pockets and channels
        /// count as surface, unlike a raw neighbor count, and thresholds transfer between
        /// molecules. <paramref name="pointCount"/> trades accuracy against time (92 ≈ ±5%,
        /// the NACCESS convention). Directions are tested in cone form: d is occluded by
        /// neighbor j iff dot(d, normalize(cj-ci)) &gt; (R²+|v|²−reachj²)/(2·R·|v|) with
        /// R = r_i + probe, reachj = r_j + probe — algebraically identical to the
        /// center-distance test but ~2× fewer flops.</summary>
        public static float[] ComputeAccessibility(PdbStructure pdb, float probeRadius = 1.4f, int pointCount = 92)
        {
            var access = new float[pdb.Atoms.Count];
            int n = pdb.Atoms.Count;
            if (n == 0) return access;

            var dirs = new Vector3[pointCount]; // golden spiral, one shared orientation (standard SR)
            const float goldenAngle = 2.39996323f; // π·(3−√5); Mathf.Sqrt isn't a constant expression
            for (int k = 0; k < pointCount; k++)
            {
                float z = 1f - (2f * k + 1f) / pointCount;
                float r = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
                float phi = goldenAngle * k;
                dirs[k] = new Vector3(r * Mathf.Cos(phi), r * Mathf.Sin(phi), z);
            }

            var posRadius = pdb.BuildPosRadius(1f); // Å space: centered xyz, w = vdW radius
            float maxR = 0f;
            for (int i = 0; i < n; i++) maxR = Mathf.Max(maxR, posRadius[i].w);
            float cell = Mathf.Max(0.5f, 2f * (maxR + probeRadius)); // ≥ max occluder center distance

            var grid = new Dictionary<(int, int, int), List<int>>(n);
            for (int i = 0; i < n; i++)
            {
                var p = posRadius[i];
                var key = ((int)Mathf.Floor(p.x / cell), (int)Mathf.Floor(p.y / cell), (int)Mathf.Floor(p.z / cell));
                if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>(8);
                list.Add(i);
            }

            var reach2 = new float[n]; // (r_j + probe)² — how far a neighbor blocks the probe center
            for (int i = 0; i < n; i++)
            {
                float rr = posRadius[i].w + probeRadius;
                reach2[i] = rr * rr;
            }

            var candDir = new List<Vector3>(64); // reused across atoms (capacity survives Clear)
            var candCos = new List<float>(64);

            for (int i = 0; i < n; i++)
            {
                var ci = posRadius[i];
                float R = Mathf.Max(ci.w, 1e-4f) + probeRadius; // probe-center distance from c_i
                float R2 = R * R;
                int cx = (int)Mathf.Floor(ci.x / cell), cy = (int)Mathf.Floor(ci.y / cell), cz = (int)Mathf.Floor(ci.z / cell);
                float candidateR2 = R + maxR + probeRadius; // loosest occluder center distance, squared below
                candidateR2 *= candidateR2;

                candDir.Clear();
                candCos.Clear();
                bool swaddled = false; // one neighbor's reach covers the whole probe-center sphere
                for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (!grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var list)) continue;
                            foreach (int j in list)
                            {
                                if (j == i) continue;
                                var cj = posRadius[j];
                                var v = new Vector3(cj.x - ci.x, cj.y - ci.y, cj.z - ci.z);
                                float dist2 = v.sqrMagnitude;
                                if (dist2 > candidateR2 || dist2 < 1e-10f) continue;
                                // cone threshold: d·v̂ > cos ⇔ probe center along d inside j's reach
                                float cos = (R2 + dist2 - reach2[j]) / (2f * R * Mathf.Sqrt(dist2));
                                if (cos >= 1f) continue; // cannot occlude any direction
                                if (cos <= -1f) { swaddled = true; break; } // occludes every direction
                                candDir.Add(v / Mathf.Sqrt(dist2));
                                candCos.Add(cos);
                            }
                            if (swaddled) break;
                        }
                if (swaddled) { access[i] = 0f; continue; }
                if (candDir.Count == 0) { access[i] = 1f; continue; }

                int visible = 0;
                for (int k = 0; k < pointCount; k++)
                {
                    var d = dirs[k];
                    bool occluded = false;
                    for (int c = 0; c < candDir.Count; c++)
                    {
                        if (d.x * candDir[c].x + d.y * candDir[c].y + d.z * candDir[c].z > candCos[c])
                        {
                            occluded = true;
                            break;
                        }
                    }
                    if (!occluded) visible++;
                }
                access[i] = (float)visible / pointCount;
            }
            return access;
        }

        const int SasaSyncBakeAtomLimit = 8000; // structures below bake inline (~ms); larger go async

        /// <summary>Bake accessibility for the current probe: inline for small structures,
        /// on a worker thread for large ones (frame budget). Newest request wins — the
        /// generation counter discards results superseded before they finished.</summary>
        void RebakeAccessibility()
        {
            if (_pdb == null) return;
            _sasaBakeGeneration++;
            if (_pdb.Atoms.Count <= SasaSyncBakeAtomLimit)
            {
                _accessibility = ComputeAccessibility(_pdb, _sasaProbe);
                ApplyColors();
                return;
            }
            var pdb = _pdb;
            float probe = _sasaProbe;
            int generation = _sasaBakeGeneration;
            _sasaTask = Task.Run(() => (generation, ComputeAccessibility(pdb, probe)));
        }

        /// <summary>Adopt a finished async bake (main thread). Called from UpdateRender.</summary>
        void PollSasaBake()
        {
            if (_sasaTask == null || !_sasaTask.IsCompleted) return;
            var task = _sasaTask;
            _sasaTask = null;
            if (task.IsFaulted)
            {
                Debug.LogError($"[MolecularViewer] SASA bake failed: {task.Exception?.GetBaseException()?.Message}");
                return;
            }
            var (generation, access) = task.Result;
            if (generation != _sasaBakeGeneration) return; // superseded — a newer bake is pending/running
            if (_pdb != null && access.Length == _pdb.Atoms.Count)
            {
                _accessibility = access;
                ApplyColors();
            }
        }

        /// <summary>Diagnostics: molecule-local bounds of a subunit's atom buffer
        /// (compare against the same chain's cartoon mesh bounds).</summary>
        public string DescribeSubunitBuffers(char chainId)
        {
            foreach (var sub in _subunits)
            {
                if (sub.ChainId != chainId) continue;
                if (sub.Atoms == null || sub.PosRadius == null) return $"chain {chainId}: no buffer";
                var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                var max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                foreach (var p in sub.PosRadius)
                {
                    min = Vector3.Min(min, new Vector3(p.x, p.y, p.z));
                    max = Vector3.Max(max, new Vector3(p.x, p.y, p.z));
                }
                return $"chain {chainId}: atoms={sub.PosRadius.Length} bufferMin={min.ToString("F2")} bufferMax={max.ToString("F2")} localBounds={sub.LocalBounds.center.ToString("F2")}/{sub.LocalBounds.size.ToString("F2")}";
            }
            return $"chain {chainId}: not found";
        }

        /// <summary>Submit this frame's draws (play mode, called from Update). Opaque
        /// subunits render first in the geometry queue (depth-written, SSAO-visible) and
        /// cast shadows; faded subunits render afterwards in the transparent queue, far to
        /// near, depth-test against the solid payload and cast nothing — no per-atom CPU
        /// sorting needed. Subunits whose GameObject is inactive (or whose effective mode is
        /// Cartoon) submit no atoms.</summary>
        public void UpdateRender()
        {
            if (!IsLoaded) return;
            PollSasaBake(); // may land while any mode is active
            PollSurfaceBurial();
            if (_mode == RenderMode.Surface) return; // surface is a plain MeshRenderer
            var cam = Camera.main;

            foreach (var sub in _subunits)
            {
                if (sub.Atoms == null || sub.Transparent) continue;
                if (!sub.GameObject.activeInHierarchy) continue;
                if (sub.EffectiveMode(_mode) != RenderMode.Spacefill) continue;
                RenderSubunit(sub, _impostorOpaque, _atomShadows);
            }

            _transparentScratch.Clear();
            foreach (var sub in _subunits)
            {
                if (sub.Atoms == null || !sub.Transparent) continue;
                if (!sub.GameObject.activeInHierarchy) continue;
                if (sub.EffectiveMode(_mode) != RenderMode.Spacefill) continue;
                var l2w = AtomObjectToWorld(sub);
                var worldBounds = TransformBounds(sub.LocalBounds, l2w);
                float dist = cam != null
                    ? (worldBounds.center - cam.transform.position).sqrMagnitude
                    : worldBounds.center.sqrMagnitude;
                _transparentScratch.Add((sub, worldBounds, dist));
            }
            _transparentScratch.Sort((x, y) => y.dist.CompareTo(x.dist)); // far first
            foreach (var (sub, worldBounds, _) in _transparentScratch)
                sub.Atoms.Render(_impostorTransparent, AtomObjectToWorld(sub), worldBounds, AtomRadiusScale(sub));
        }

        /// <summary>Object-to-world matrix the atoms of <paramref name="chainId"/> are drawn
        /// with. By contract the subunit's own <c>localToWorldMatrix</c> — exactly what Unity
        /// drives that subunit's cartoon mesh with, so the two stay locked together under any
        /// molecule-root transform. Zero for an unknown chain.</summary>
        public Matrix4x4 GetAtomObjectToWorld(char chainId)
        {
            foreach (var sub in _subunits)
                if (sub.ChainId == chainId && sub.GameObject != null)
                    return AtomObjectToWorld(sub);
            return Matrix4x4.zero;
        }

        /// <summary>Atom buffers hold subunit-local coordinates and subunits live under the
        /// molecule root, so the subunit's local-to-world already composes the root. Do NOT
        /// multiply <c>_root.localToWorldMatrix</c> in front (the original code did): that
        /// applied every root rotation twice — Inspector X = 30° drew the atoms at 60°, and X
        /// combined with Y turned them about no recognisable world axis, off their cartoon.</summary>
        static Matrix4x4 AtomObjectToWorld(Subunit sub) => sub.GameObject.transform.localToWorldMatrix;

        /// <summary>Atom-radius multiplier the atoms of <paramref name="chainId"/> are drawn
        /// with: the scale of the subunit's hierarchy (molecule root × subunit). Zero for an
        /// unknown chain.</summary>
        public float GetAtomRadiusScale(char chainId)
        {
            foreach (var sub in _subunits)
                if (sub.ChainId == chainId && sub.GameObject != null)
                    return AtomRadiusScale(sub.GameObject.transform.lossyScale);
            return 0f;
        }

        /// <summary>Atom radii sit in the vertex data, outside the object-to-world matrix, so a
        /// scaled GameObject has to scale them explicitly (the original shader used the buffer
        /// radius as-is: a root scaled 2x spread the atoms out at their old size). Uniform
        /// scaling maps exactly. A sphere impostor cannot become an ellipsoid, so under
        /// non-uniform scaling the radius follows the volume-equivalent (geometric mean) scale
        /// and the atoms stay spheres. Mirrored (negative) scales keep the radius; collapsed
        /// axes are floored so the factor is never zero.</summary>
        public static float AtomRadiusScale(Vector3 lossyScale)
        {
            float sx = Mathf.Max(Mathf.Abs(lossyScale.x), 1e-4f);
            float sy = Mathf.Max(Mathf.Abs(lossyScale.y), 1e-4f);
            float sz = Mathf.Max(Mathf.Abs(lossyScale.z), 1e-4f);
            return Mathf.Pow(sx * sy * sz, 1f / 3f);
        }

        static float AtomRadiusScale(Subunit sub) => AtomRadiusScale(sub.GameObject.transform.lossyScale);

        void RenderSubunit(Subunit sub, Material material, bool castShadows = false)
        {
            if (material == null || !sub.Atoms.HasData) return;
            var objectToWorld = AtomObjectToWorld(sub);
            sub.Atoms.Render(material, objectToWorld, TransformBounds(sub.LocalBounds, objectToWorld), AtomRadiusScale(sub), castShadows);
        }

        static Bounds TransformBounds(Bounds b, Matrix4x4 m)
        {
            var center = m.MultiplyPoint3x4(b.center);
            var ax = m.MultiplyVector(new Vector3(b.extents.x, 0, 0));
            var ay = m.MultiplyVector(new Vector3(0, b.extents.y, 0));
            var az = m.MultiplyVector(new Vector3(0, 0, b.extents.z));
            var extents = new Vector3(
                Mathf.Abs(ax.x) + Mathf.Abs(ay.x) + Mathf.Abs(az.x),
                Mathf.Abs(ax.y) + Mathf.Abs(ay.y) + Mathf.Abs(az.y),
                Mathf.Abs(ax.z) + Mathf.Abs(ay.z) + Mathf.Abs(az.z));
            return new Bounds(center, extents * 2f);
        }

        /// <summary>Re-apply per-subunit visibility (mode) and opacity state — call
        /// after external code mutates the SubunitDisplay components.</summary>
        public void RefreshSubunitStates()
        {
            if (!IsLoaded) return;
            ApplyMode();
            ApplyColors();
        }

        void ApplyMode()
        {
            // per-subunit: each subunit's cartoon node shows iff its effective mode is
            // Cartoon (a Spacefill/Cartoon mix within one viewer is legal via overrides)
            foreach (var (go, _, chainIndex) in _cartoonParts)
            {
                if (go == null) continue;
                var sub = _subunitByChainIndex[chainIndex];
                bool cartoonOn = sub != null && sub.EffectiveMode(_mode) == RenderMode.Cartoon;
                go.SetActive(cartoonOn);
            }
            if (_surfaceObject != null) _surfaceObject.SetActive(_mode == RenderMode.Surface);
            ApplySurfaceBurial(); // entering Surface mode with SASA AO on starts the lookup here
        }

        /// <summary>Highlight residues in one chain: selected residues render in
        /// <paramref name="tint"/> (default amber), all other atoms of the chain dim to
        /// <paramref name="othersDim"/>; that chain's ribbon dims by the same factor. Pass an
        /// empty list to clear one chain; <see cref="ClearResidueHighlights"/> clears all.
        /// Ribbons cannot take per-residue color (URP Lit has no vertex colors) — they only
        /// dim. Composes multiplicatively with SASA burial AO.</summary>
        public void SetResidueHighlights(char chainId, IReadOnlyList<int> resSeqs, Color? tint = null, float othersDim = 0.35f)
        {
            if (resSeqs == null || resSeqs.Count == 0)
            {
                _highlightResidues.Remove(chainId);
                _highlightTints.Remove(chainId);
                ApplyColors();
                return;
            }
            _highlightResidues[chainId] = new HashSet<int>(resSeqs);
            _highlightTints[chainId] = tint ?? new Color(1f, 0.85f, 0.25f);
            _highlightDim = Mathf.Clamp01(othersDim);
            ApplyColors();
        }

        /// <summary>Remove all residue highlights.</summary>
        public void ClearResidueHighlights()
        {
            if (_highlightResidues.Count == 0) return;
            _highlightResidues.Clear();
            _highlightTints.Clear();
            ApplyColors();
        }

        /// <summary>Composed display color for one atom: base color × SASA burial (if on) ×
        /// residue-highlight state (selected → tint, others × dim), with the effective chain
        /// alpha. Single source of truth shared by <see cref="ApplyColors"/> and
        /// <see cref="TryGetAtomColor"/> — keep any new term in ONE place: here.</summary>
        Vector4 ComposeAtomDisplayColor(int atomIndex)
        {
            var atom = _pdb.Atoms[atomIndex];
            var c = _baseColors[atomIndex];
            if (_sasaAO)
            {
                // bake reads may trail the toggle (async bake) — unbaked atoms count as exposed
                float access = atomIndex < _accessibility.Length ? _accessibility[atomIndex] : 1f;
                float occlusion = _sasaStrength * (1f - access);
                c = new Vector4(c.x * (1f - occlusion), c.y * (1f - occlusion), c.z * (1f - occlusion), 1f);
            }

            var chain = _pdb.Chains[atom.ChainIndex];
            float alpha = AtomAlpha(atom.ChainIndex);
            if (_highlightResidues.Count > 0 && _highlightResidues.TryGetValue(chain.Id, out var set))
            {
                int seq = atom.ResidueIndex >= 0 && atom.ResidueIndex < chain.Residues.Count
                    ? chain.Residues[atom.ResidueIndex].Seq
                    : -1;
                if (set.Contains(seq))
                    return new Vector4(_highlightTints[chain.Id].r, _highlightTints[chain.Id].g, _highlightTints[chain.Id].b, alpha);
                c = new Vector4(c.x * _highlightDim, c.y * _highlightDim, c.z * _highlightDim, 1f);
            }
            return new Vector4(c.x, c.y, c.z, alpha);
        }

        /// <summary>Effective per-atom alpha: chain alpha from the focus settings, overridden by
        /// the subunit's alpha override (per-subunit override wins, as everywhere).</summary>
        float AtomAlpha(byte chainIndex)
        {
            float chainAlpha = chainIndex < _chainAlpha.Length ? _chainAlpha[chainIndex] : 1f;
            var sub = _subunitByChainIndex.TryGetValue(chainIndex, out var s) ? s : null;
            return sub != null ? sub.EffectiveAlpha(chainAlpha) : chainAlpha;
        }

        /// <summary>Diagnostic readback of the composed color (base × burial × highlight, and the
        /// effective alpha) the atoms are drawn with — same code path as the per-frame buffer
        /// fill, so tests and scripts verify what actually renders. False for an out-of-range
        /// index or before Load.</summary>
        public bool TryGetAtomColor(int atomIndex, out Vector4 color)
        {
            color = default;
            if (!IsLoaded || _pdb == null || atomIndex < 0 || atomIndex >= _pdb.Atoms.Count) return false;
            color = ComposeAtomDisplayColor(atomIndex);
            return true;
        }

        void ApplyColors()
        {
            if (!IsLoaded || _pdb == null) return;
            if (_baseColors.Length != _pdb.Atoms.Count)
                _baseColors = _coloring == ColorMode.Element ? _pdb.BuildElementColors() : _pdb.BuildChainColors();

            foreach (var sub in _subunits)
            {
                if (sub.Atoms == null) continue;
                float chainAlpha = sub.ChainIndex < _chainAlpha.Length ? _chainAlpha[sub.ChainIndex] : 1f;
                sub.Transparent = sub.EffectiveAlpha(chainAlpha) < 0.999f; // routes opaque vs transparent draws

                var colors = new Vector4[sub.AtomIndices.Count];
                for (int k = 0; k < sub.AtomIndices.Count; k++)
                    colors[k] = ComposeAtomDisplayColor(sub.AtomIndices[k]);
                sub.Atoms.SetColors(colors);
            }
            ApplyCartoonSurface();
            ApplySurfaceBurial();
        }

        /// <summary>SASA burial AO on the molecular surface: each vertex takes the burial of its
        /// nearest atom (factor = 1 − strength × (1 − accessibility)), so pockets, clefts and
        /// buried interfaces darken while the exposed outline keeps its color. The factors travel
        /// to the surface shader as a small lookup texture indexed by vertex id — the surface
        /// mesh asset is neither copied nor modified (writing vertex colors back into a 340k-vertex
        /// mesh copy cost 4.6 s on the main thread, every time).</summary>
        void ApplySurfaceBurial()
        {
            if (_surfaceObject == null || _surfaceMeshAsset == null || _pdb == null) return;
            var surfaceRenderer = _surfaceObject.GetComponent<MeshRenderer>();
            // only a viewer that actually shows the surface pays for the lookup
            bool active = _sasaAO && _mode == RenderMode.Surface
                          && _surfaceMeshAsset.isReadable && _accessibility.Length == _pdb.Atoms.Count;
            if (!active)
            {
                if (_surfaceBurial != null) ReleaseSurfaceBurial();
                _surfaceProps.SetFloat("_BurialOn", 0f);
                surfaceRenderer.SetPropertyBlock(_surfaceProps);
                return;
            }

            if (_surfaceNearestAtom == null)
            {
                if (_surfaceNearestTask == null)
                {
                    // ~1.4 s of pure array math for a 340k-vertex surface — too long for a
                    // frame, so it runs off the main thread; the mesh lives in molecule-local
                    // scene units, the space BuildPosRadius emits
                    var vertices = _surfaceMeshAsset.vertices;
                    var atoms = _pdb.BuildPosRadius(_scale);
                    float reach = SurfaceAtomReachAngstrom * _scale;
                    int generation = _surfaceGeneration;
                    _surfaceNearestTask = Task.Run(() => (generation, ComputeNearestAtoms(vertices, atoms, reach)));
                }
                return; // unshaded until the lookup lands (PollSurfaceBurial applies it)
            }
            UploadSurfaceBurial();
        }

        /// <summary>Fold the per-atom accessibility into per-vertex factors and push them to the
        /// surface shader as a lookup texture.</summary>
        void UploadSurfaceBurial()
        {
            if (_surfaceBurial == null || _surfaceBurial.Length != _surfaceNearestAtom.Length)
                _surfaceBurial = new float[_surfaceNearestAtom.Length];
            int rows = (_surfaceBurial.Length + BurialTextureWidth - 1) / BurialTextureWidth;
            if (_burialTexture == null || _burialTexture.height < rows)
            {
                DestroyObject(_burialTexture);
                _burialTexture = new Texture2D(BurialTextureWidth, rows, TextureFormat.R8, false, false)
                {
                    name = "SurfaceBurialAO",
                    hideFlags = HideFlags.DontSave,
                    filterMode = FilterMode.Point, // exact per-vertex lookups, never filtered
                    wrapMode = TextureWrapMode.Clamp,
                };
            }
            var data = new byte[_burialTexture.width * _burialTexture.height]; // zero-padded past the last vertex
            for (int i = 0; i < _surfaceBurial.Length; i++)
            {
                int atom = _surfaceNearestAtom[i];
                float factor = atom >= 0 ? 1f - _sasaStrength * (1f - _accessibility[atom]) : 1f;
                _surfaceBurial[i] = factor;
                data[i] = (byte)(factor * 255f + 0.5f);
            }
            _burialTexture.LoadRawTextureData(data);
            _burialTexture.Apply(false, false);

            var surfaceRenderer = _surfaceObject.GetComponent<MeshRenderer>();
            _surfaceProps.SetFloat("_BurialOn", 1f);
            _surfaceProps.SetTexture("_BurialTex", _burialTexture);
            // the shader needs the layout to turn a vertex id into a texel; *_TexelSize is not
            // auto-filled for a property-block texture
            _surfaceProps.SetVector("_BurialTexSize", new Vector4(1f / _burialTexture.width, 1f / _burialTexture.height, _burialTexture.width, _burialTexture.height));
            surfaceRenderer.SetPropertyBlock(_surfaceProps);
        }

        /// <summary>Per-vertex color multiplier of the surface's SASA burial AO (1 = exposed);
        /// null while the feature is off or the background lookup has not landed yet.</summary>
        public IReadOnlyList<float> SurfaceBurial => _surfaceBurial;

        void ReleaseSurfaceBurial()
        {
            DestroyObject(_burialTexture);
            _burialTexture = null;
            _surfaceBurial = null;
        }

        /// <summary>Adopt a finished background nearest-atom lookup (main thread, from UpdateRender).
        /// A lookup superseded by a newer surface or structure is discarded.</summary>
        void PollSurfaceBurial()
        {
            if (_surfaceNearestTask == null || !_surfaceNearestTask.IsCompleted) return;
            var task = _surfaceNearestTask;
            _surfaceNearestTask = null;
            if (task.IsFaulted)
            {
                Debug.LogError($"[MolecularViewer] Surface nearest-atom lookup failed: {task.Exception?.GetBaseException()?.Message}");
                return;
            }
            var (generation, nearest) = task.Result;
            if (generation != _surfaceGeneration || _surfaceMeshAsset == null) return;
            _surfaceNearestAtom = nearest;
            ApplySurfaceBurial();
        }

        /// <summary>How far (Å) a surface vertex can be from the centre of the atom it belongs to:
        /// vdW radius + probe ≈ 3.1 Å, plus slack for the smoothed iso-surface.</summary>
        const float SurfaceAtomReachAngstrom = 4.5f;

        /// <summary>Index of the closest atom centre for each point, or −1 when no atom lies within
        /// <paramref name="searchRadius"/>. Uniform grid over the atom centres; all inputs share
        /// one space. The per-point loop is parallel (read-only inputs) — this is seconds of work
        /// for a large surface, so callers handling big meshes run it on a worker thread.</summary>
        public static int[] ComputeNearestAtoms(IList<Vector3> points, Vector4[] atomPosRadius, float searchRadius)
        {
            var nearest = new int[points.Count];
            int n = atomPosRadius.Length;
            if (n == 0 || searchRadius <= 0f)
            {
                Array.Fill(nearest, -1);
                return nearest;
            }

            var grid = new Dictionary<(int, int, int), List<int>>(n);
            for (int i = 0; i < n; i++)
            {
                var p = atomPosRadius[i];
                var key = ((int)Mathf.Floor(p.x / searchRadius), (int)Mathf.Floor(p.y / searchRadius), (int)Mathf.Floor(p.z / searchRadius));
                if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>(8);
                list.Add(i);
            }

            float reach2 = searchRadius * searchRadius;
            Parallel.For(0, points.Count, v =>
            {
                var p = points[v];
                int cx = (int)Mathf.Floor(p.x / searchRadius), cy = (int)Mathf.Floor(p.y / searchRadius), cz = (int)Mathf.Floor(p.z / searchRadius);
                int best = -1;
                float best2 = reach2;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (!grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var list)) continue;
                            foreach (int i in list)
                            {
                                var q = atomPosRadius[i];
                                float ddx = q.x - p.x, ddy = q.y - p.y, ddz = q.z - p.z;
                                float d2 = ddx * ddx + ddy * ddy + ddz * ddz;
                                if (d2 < best2)
                                {
                                    best2 = d2;
                                    best = i;
                                }
                            }
                        }
                nearest[v] = best;
            });
            return nearest;
        }

        void ApplyCartoonSurface()
        {
            foreach (var (go, material, chainIndex) in _cartoonParts)
            {
                if (go == null) continue;
                var sub = _subunitByChainIndex[chainIndex];
                float chainAlpha = chainIndex < _chainAlpha.Length ? _chainAlpha[chainIndex] : 1f;
                float alpha = sub != null ? sub.EffectiveAlpha(chainAlpha) : chainAlpha;
                var color = ChainPaletteColor(chainIndex);
                // ribbons can't take per-residue vertex colors, but they dim with the chain
                if (_pdb != null && _highlightResidues.TryGetValue(_pdb.Chains[chainIndex].Id, out _))
                    color = new Color(color.r * _highlightDim, color.g * _highlightDim, color.b * _highlightDim);
                UrpMaterialUtil.ConfigureLitSurface(material, color, alpha);
            }
        }

        void ApplySurfaceMaterial()
        {
            if (_surfaceObject == null) return;
            var renderer = _surfaceObject.GetComponent<MeshRenderer>();
            // swap shader variant when crossing the opaque threshold
            string wanted = _surfaceAlpha < 0.999f ? SurfaceTransparentShaderName : SurfaceShaderName;
            if (renderer.sharedMaterial == null || renderer.sharedMaterial.shader.name != wanted)
            {
                foreach (var m in _ownedMaterials)
                    if (m != null && m.shader.name == wanted && m.HasProperty("_Alpha"))
                    {
                        renderer.sharedMaterial = m;
                        break;
                    }
                if (renderer.sharedMaterial == null || renderer.sharedMaterial.shader.name != wanted)
                    renderer.sharedMaterial = CreateMaterial(wanted);
            }
            renderer.sharedMaterial.SetFloat("_Alpha", _surfaceAlpha);
        }

        public static Color ChainPaletteColor(int chainIndex)
            => PdbStructure.ChainPaletteColor(chainIndex);

        /// <summary>Position <paramref name="cam"/> so the whole structure fits in view.</summary>
        public void FitCamera(Camera cam, float padding = 1.15f) => FitCameraTo(cam, WorldBounds, padding);

        /// <summary>Bounds to frame when a viewer auto-fits its camera: <paramref name="own"/>,
        /// plus every other loaded viewer in the scene that also auto-fits
        /// (<paramref name="autoFitPeers"/>). Several viewers then share one stable framing —
        /// the last to finish loading no longer pulls the camera onto itself.</summary>
        public static Bounds AutoFitBounds(Bounds own, IReadOnlyList<MoleculeRenderer> autoFitPeers)
        {
            var frame = own;
            if (autoFitPeers == null) return frame;
            foreach (var peer in autoFitPeers)
                if (peer != null && peer.IsLoaded)
                    frame.Encapsulate(peer.WorldBounds);
            return frame;
        }

        public static void FitCameraTo(Camera cam, Bounds worldBounds, float padding = 1.15f)
        {
            if (cam == null) return;
            float radius = Mathf.Max(worldBounds.extents.magnitude, 0.01f);
            float dist = radius / Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * padding;
            var direction = new Vector3(0.7f, 0.35f, -1f).normalized;
            cam.transform.position = worldBounds.center + direction * dist;
            cam.transform.LookAt(worldBounds.center);
            cam.nearClipPlane = Mathf.Max(0.01f, dist * 0.002f);
            cam.farClipPlane = dist * 4f + radius * 4f;
        }

        Material CreateMaterial(string shaderName)
        {
            var shader = Shader.Find(shaderName);
            if (shader == null)
            {
                Debug.LogError($"[MolecularViewer] Shader '{shaderName}' not found. " +
                               "For builds add the Molecular Viewer shaders to Always Included Shaders.");
                return null;
            }
            var m = new Material(shader);
            _ownedMaterials.Add(m);
            return m;
        }

        static void DestroyObject(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj); // edit-mode callers (tests, editor tooling)
        }

        void Cleanup()
        {
            foreach (var sub in _subunits) sub.Atoms?.Dispose();
            _subunits.Clear();
            _subunitByChainIndex.Clear();
            foreach (var (go, _, _) in _cartoonParts)
                DestroyObject(go);
            _cartoonParts.Clear();
            DestroyObject(_surfaceObject);
            _surfaceObject = null;
            ReleaseSurfaceBurial();
            _surfaceMeshAsset = null;
            _surfaceNearestAtom = null;
            _surfaceNearestTask = null; // a running lookup is orphaned; its result is discarded via the generation
            _surfaceGeneration++;
            foreach (var m in _ownedMaterials)
                DestroyObject(m);
            _ownedMaterials.Clear();
            _sasaTask = null; // orphaned worker result is discarded via the generation counter
            IsLoaded = false;
            _pdb = null;
        }

        public void Dispose() => Cleanup();
    }
}

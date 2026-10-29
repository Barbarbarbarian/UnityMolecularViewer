// Molecular Viewer — high-level renderer facade. Builds a per-subunit GameObject
// hierarchy (named from COMPND, e.g. "alpha_A") that owns its atom batch and
// cartoon mesh, so animated subunits (ATP synthase rotor, ...) move their atoms.
// Exposes representation / color mode / per-chain alpha switching.

using System;
using System.Collections.Generic;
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
        readonly List<Material> _ownedMaterials = new List<Material>();
        Material _impostorOpaque;
        Material _impostorTransparent;
        readonly List<(Subunit sub, Bounds bounds, float dist)> _transparentScratch = new List<(Subunit, Bounds, float)>();

        float[] _chainAlpha = Array.Empty<float>();
        float[] _bakedAO = Array.Empty<float>();
        Vector4[] _baseColors = Array.Empty<Vector4>();

        bool _densityAO;
        float _densityAORadius = 6f;
        float _densityAOFullCount = 30f;
        float _densityAOStrength = 0.35f;
        float _surfaceAlpha = 1f;
        RenderMode _mode = RenderMode.Spacefill;
        ColorMode _coloring = ColorMode.Element;
        readonly Dictionary<char, (int mode, float alpha)> _overrideRecords = new Dictionary<char, (int, float)>();

        public bool IsLoaded { get; private set; }
        public PdbStructure Structure => _pdb;
        public Bounds WorldBounds { get; private set; }
        public int SubunitCount => _subunits.Count;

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

        /// <summary>Stylized baked ambient occlusion (neighbor-density darkening). The
        /// recommended AO source is URP SSAO; this is a cheap alternative.</summary>
        public bool DensityAO
        {
            get => _densityAO;
            set { _densityAO = value; ApplyColors(); }
        }

        /// <summary>Tune the baked AO: neighbor search radius (Å), the neighbor count
        /// that reaches full darkening, and the darkening ceiling. Recomputes the
        /// per-atom occlusion and recolors; only visible once <see cref="DensityAO"/> is on.</summary>
        public void SetDensityAOParams(float radius, float fullCount, float strength)
        {
            radius = Mathf.Max(1f, radius); // also the spatial-hash cell size — must stay > 0
            fullCount = Mathf.Max(1f, fullCount);
            strength = Mathf.Clamp01(strength);
            if (Mathf.Approximately(radius, _densityAORadius) &&
                Mathf.Approximately(fullCount, _densityAOFullCount) &&
                Mathf.Approximately(strength, _densityAOStrength))
                return;
            _densityAORadius = radius;
            _densityAOFullCount = fullCount;
            _densityAOStrength = strength;
            if (_pdb != null)
            {
                _bakedAO = ComputeBakedAO(_pdb, radius, fullCount, strength);
                ApplyColors();
            }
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
            WorldBounds = new Bounds(Vector3.zero, extents * 2f + Vector3.one * 0.001f);

            _chainAlpha = new float[pdb.Chains.Count];
            Array.Fill(_chainAlpha, 1f);
            _bakedAO = ComputeBakedAO(pdb, _densityAORadius, _densityAOFullCount, _densityAOStrength);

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
            if (mesh == null || _pdb == null) return;

            _surfaceObject = new GameObject("Surface");
            _surfaceObject.transform.SetParent(_root, false);
            _surfaceObject.hideFlags = HideFlags.DontSave;
            _surfaceObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = _surfaceObject.AddComponent<MeshRenderer>();
            // atomic-scale bumps + directional shadow maps = shadow acne; AO carries the depth cueing instead
            renderer.receiveShadows = false;
            var material = CreateMaterial(_surfaceAlpha < 0.999f ? SurfaceTransparentShaderName : SurfaceShaderName);
            material.SetFloat("_Alpha", _surfaceAlpha);
            renderer.sharedMaterial = material;
            _surfaceObject.SetActive(_mode == RenderMode.Surface && IsLoaded);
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

        /// <summary>Stylized AO from neighbor density: atoms buried inside the structure darken.
        /// fullCount is the neighbor count that reaches full occlusion — surface atoms sit
        /// around 10-15 within the default radius, buried atoms 40+, so the threshold must
        /// sit between them or the whole model darkens uniformly. Returns per-atom
        /// occlusion in [0, strength].</summary>
        public static float[] ComputeBakedAO(PdbStructure pdb, float radius = 6f, float fullCount = 30f, float strength = 0.35f)
        {
            var ao = new float[pdb.Atoms.Count];
            if (pdb.Atoms.Count == 0) return ao;

            var grid = new Dictionary<(int, int, int), List<int>>();
            for (int i = 0; i < pdb.Atoms.Count; i++)
            {
                var p = pdb.Atoms[i].Position;
                var key = ((int)Mathf.Floor(p.x / radius), (int)Mathf.Floor(p.y / radius), (int)Mathf.Floor(p.z / radius));
                if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>();
                list.Add(i);
            }
            float r2 = radius * radius;
            for (int i = 0; i < pdb.Atoms.Count; i++)
            {
                var p = pdb.Atoms[i].Position;
                int cx = (int)Mathf.Floor(p.x / radius), cy = (int)Mathf.Floor(p.y / radius), cz = (int)Mathf.Floor(p.z / radius);
                int count = 0;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (!grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var list)) continue;
                            foreach (int j in list)
                            {
                                if (j == i) continue;
                                var q = pdb.Atoms[j].Position;
                                if ((q - p).sqrMagnitude <= r2) count++;
                            }
                        }
                ao[i] = strength * Mathf.Clamp01(count / fullCount);
            }
            return ao;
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
        /// subunits render first in the geometry queue (depth-written, SSAO-visible);
        /// faded subunits render afterwards in the transparent queue, far-to-near, and
        /// depth-test against the solid payload — no per-atom CPU sorting needed.
        /// Subunits whose GameObject is inactive (or whose effective mode is Cartoon)
        /// submit no atoms.</summary>
        public void UpdateRender()
        {
            if (!IsLoaded) return;
            if (_mode == RenderMode.Surface) return; // surface is a plain MeshRenderer
            var cam = Camera.main;
            var rootL2W = _root.localToWorldMatrix;

            foreach (var sub in _subunits)
            {
                if (sub.Atoms == null || sub.Transparent) continue;
                if (!sub.GameObject.activeInHierarchy) continue;
                if (sub.EffectiveMode(_mode) != RenderMode.Spacefill) continue;
                RenderSubunit(sub, _impostorOpaque, rootL2W);
            }

            _transparentScratch.Clear();
            foreach (var sub in _subunits)
            {
                if (sub.Atoms == null || !sub.Transparent) continue;
                if (!sub.GameObject.activeInHierarchy) continue;
                if (sub.EffectiveMode(_mode) != RenderMode.Spacefill) continue;
                var l2w = rootL2W * sub.GameObject.transform.localToWorldMatrix;
                var worldBounds = TransformBounds(sub.LocalBounds, l2w);
                float dist = cam != null
                    ? (worldBounds.center - cam.transform.position).sqrMagnitude
                    : worldBounds.center.sqrMagnitude;
                _transparentScratch.Add((sub, worldBounds, dist));
            }
            _transparentScratch.Sort((x, y) => y.dist.CompareTo(x.dist)); // far first
            foreach (var (sub, worldBounds, _) in _transparentScratch)
            {
                var l2w = rootL2W * sub.GameObject.transform.localToWorldMatrix;
                sub.Atoms.Render(_impostorTransparent, l2w, worldBounds);
            }
        }

        void RenderSubunit(Subunit sub, Material material, Matrix4x4 rootL2W)
        {
            if (material == null || !sub.Atoms.HasData) return;
            var l2w = rootL2W * sub.GameObject.transform.localToWorldMatrix;
            var worldBounds = TransformBounds(sub.LocalBounds, l2w);
            sub.Atoms.Render(material, l2w, worldBounds);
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
                float alpha = sub.EffectiveAlpha(chainAlpha); // per-subunit override wins
                sub.Transparent = alpha < 0.999f;

                var colors = new Vector4[sub.AtomIndices.Count];
                for (int k = 0; k < sub.AtomIndices.Count; k++)
                {
                    int i = sub.AtomIndices[k];
                    var c = _baseColors[i];
                    if (_densityAO)
                    {
                        float occlusion = _bakedAO[i];
                        c = new Vector4(c.x * (1f - occlusion), c.y * (1f - occlusion), c.z * (1f - occlusion), 1f);
                    }
                    colors[k] = new Vector4(c.x, c.y, c.z, alpha);
                }
                sub.Atoms.SetColors(colors);
            }
            ApplyCartoonSurface();
        }

        void ApplyCartoonSurface()
        {
            foreach (var (go, material, chainIndex) in _cartoonParts)
            {
                if (go == null) continue;
                var sub = _subunitByChainIndex[chainIndex];
                float chainAlpha = chainIndex < _chainAlpha.Length ? _chainAlpha[chainIndex] : 1f;
                float alpha = sub != null ? sub.EffectiveAlpha(chainAlpha) : chainAlpha;
                UrpMaterialUtil.ConfigureLitSurface(material, ChainPaletteColor(chainIndex), alpha);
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
            foreach (var m in _ownedMaterials)
                DestroyObject(m);
            _ownedMaterials.Clear();
            IsLoaded = false;
            _pdb = null;
        }

        public void Dispose() => Cleanup();
    }
}

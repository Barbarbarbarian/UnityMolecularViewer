# Molecular Viewer (com.cybermaestro.moleculeviewer)

<p align="center">
  <img src="Documentation~/hero.png" alt="ATP synthase in the three representations side by side — molecular surface, cartoon and space-fill — each casting a shadow onto the ground" width="100%">
</p>

Real-time PDB molecular structure rendering for Unity (URP), built for large
structures (tested with 38k-atom cryo-EM ATP synthase) with fully batched
drawing: **1-3 draw calls for the whole molecule**. Above: one structure in all
three representations — molecular surface, cartoon and space-fill — lit by a
single set of scene lights (*Scene lighting*, below), every representation
casting and receiving shadows.

## Features

- **Runtime structure parsing** — legacy PDB **and PDBx-mmCIF** (the current
  archive standard: atom_site loops, entity-based subunit names, struct_conf /
  struct_sheet_range secondary structure, quoted + multiline values, first model
  of multi-model files). Format auto-detected by extension or `data_` header.
  3 MB files parse in ~0.3 s on a background thread. Verified against real files:
  6J5J.cif parses identically to its legacy twin, and AlphaFold DB models load directly.
- **Spacefill** — van-der-Waals spheres as ray-cast impostors: one
  `Graphics.RenderPrimitives` call for all atoms, mathematically perfect sphere
  silhouettes at any zoom, per-pixel depth so spheres inter-occlude correctly
  (and act as occluders for SSAO via the DepthOnly pass). Each sphere's quad is sized
  to the exact bounding box of its visible silhouette — cut to the screen, and empty
  for atoms the camera cannot see — so atoms stay round right up against the camera
  (a fixed-size billboard is cut flat closer than ~5 radii) without off-screen
  overdraw when the camera sits inside the molecule.
- **Cartoon** — secondary-structure ribbons: Catmull-Rom spline through the CA
  trace, helix ribbon / sheet arrow (C-terminal taper) / coil tube profiles
  oriented by the carbonyl-O peptide-plane direction. One static mesh per chain,
  stock URP Lit (shadows included while opaque — see *Shadows*).
- **Molecular surface** — metaball-style fused surface (gaussian density field →
  Surface Nets → component filter → Laplacian smoothing), **vertex colors from
  the dominant atom** (CPK element or chain palette). Editor-time generation via
  **Tools > Molecular Viewer > Generate Surface Asset** (async, cached as a Mesh
  asset; 38k atoms ≈ 4 s at 1.0 Å cell). Rendered with `MolecularViewer/SurfaceLit`,
  which casts and receives shadows like any Lit mesh.
- **Focus transparency** — per-chain alpha: chains named in the controller's
  *Opaque Chains* stay solid, the rest fade — e.g. fade the ATP synthase shell
  (alpha/beta) to reveal the γ rotor shaft. Atoms are split into opaque and
  transparent buffer partitions: solid payload writes depth first, the faded
  shell blends over it with correct occlusion and **no CPU sorting**.
- **Ambient occlusion** — two complementary sources, both tunable on the controller
  Inspector:
  - *SSAO* — URP's SSAO renderer feature. The package's shaders sample its occlusion
    texture, so atoms, ribbons and the surface pick it up like any other URP
    geometry. *SSAO Radius* (world units) and *SSAO Intensity* are pushed into the
    URP renderer assets live (editor and play mode, persisted). It is screen-space
    and opaque-only: anything faded (Shell Alpha below 1) leaves the depth prepass
    and is skipped. ~0.3 suits atoms; the smooth molecular surface needs ~1–2.
  - *SASA burial AO* — Shrake-Rupley solvent accessibility, baked per atom (pockets
    and channels resolve correctly and thresholds transfer between molecules, which
    a raw neighbor count cannot do). Darkens buried atoms and — through their
    nearest atoms — the molecular surface, so pockets, clefts and buried interfaces
    go dark in Surface mode too. *Probe Radius* (1.4 Å = water; rebake is async for
    large structures) and *Strength* (recolors instantly). The per-vertex factor reaches
    the surface shader as a small lookup texture — the surface mesh asset is neither
    copied nor modified, and the lookup runs on a worker thread. Ribbons are not
    affected (URP Lit has no vertex colors).
- **Scene lighting** — all three representations take the scene's lighting like
  any other geometry: the key light (the scene's sun, shaded close to Lambert),
  every additional per-pixel light — directional, point or spot, with its
  distance and spot attenuation — and the ambient / light-probe gradient, one to
  one. Light the viewer once and surface, ribbons and atoms agree; the hero image
  is a warm key, a cool fill and a back rim over a deep-green gradient skybox,
  plus a scene post-processing volume (ACES tonemapping, a touch of bloom, a
  faint vignette). Not taken: light cookies, reflection probes; on the Forward+
  rendering path only the key light reaches atoms and surface.
- **Shadows** — space-fill atoms and the molecular surface cast them and receive
  them (*Shadows*, below): the key light's shadows fall on them from whatever
  casts — ribbons, scene geometry, one another, the atoms themselves — and they
  cast onto one another and onto whatever lies behind them. The controller's
  *Atom Shadows* switch turns the atoms' casting off (receiving stays) for large
  structures on weak GPUs.
- **Color modes** — element CPK colors or per-chain palette; recoloring re-uploads
  a buffer, no geometry rebuild.
- **MD trajectory playback** — GROMACS **XTC** files (bit-exact port of
  libxdrfile's decompression). Set *Trajectory File* on the controller: frames
  advance at *Trajectory FPS*, atom positions re-upload per frame; solvent atoms
  (HOH/SOL/WAT/TIP3) map out automatically via the topology's atom serials.
- **Subunit GameObject hierarchy** — every chain becomes a named subunit node
  (`alpha_A`, `gamma_G`, … from the COMPND records) owning its atom batch and
  cartoon mesh: rotating/animating a subunit moves its atoms via a per-subunit
  transform uniform. `SubunitSpin` (demo component) spins one subunit around an
  axis — the ATP synthase rotor in three lines of inspector setup.

## Quick start

1. Copy PDB files into `<project>/Assets/StreamingAssets/Pdb/`.
2. Menu **Tools > Molecular Viewer > Build Viewer Scene** — creates
   `Assets/Scenes/MoleculeViewer.unity` with a controller loading `6J5J.pdb`.
3. **Tools > Molecular Viewer > Generate Surface Asset** — pick a PDB, get a
   cached surface Mesh in `Assets/MoleculeSurfaces/`; assign it to the
   controller's *Surface Mesh* and switch Render Mode to Surface.
4. For AO, add the **SSAO Renderer Feature** (Source: Depth) to your URP
   renderer; impostor atoms participate automatically.
5. Focus transparency: set *Opaque Chains* (e.g. `G` for the ATP synthase rotor)
   and *Shell Alpha* (e.g. 0.25).
6. Subunit animation: add **Subunit Spin (demo)** to the controller (chain `G`,
   axis = molecule's long axis) — or drive `GetSubunit('G').transform` yourself.
7. MD playback: drop a `.xtc` next to the structure, set *Trajectory File*.
   Keep in mind: the topology must parse to the same atom ordering as the
   trajectory (hydrogens are kept automatically); cartoon/surface geometry
   stays at the loaded shape — only atom spheres follow the frames.

## Notes on the hierarchy

```
MoleculeViewer          ← controller (+ optional SubunitSpin)
└─ Subunits
   ├─ alpha_A           ← rotate/-animate this node
   │  └─ Cartoon        ← per-chain ribbon mesh
   ├─ beta_D …
   └─ gamma_G
└─ Surface              ← merged surface (static; per-subunit split is planned)
```

- The viewer's transform is honoured by every representation — atoms, ribbons and
  surface all follow the molecule root (move / rotate / scale it like any other
  GameObject). Atom impostors read the subunit transform per frame (`_ObjectToWorld`
  uniform, plus `_RadiusScale` so atom radii grow with the scale). Uniform scaling
  maps exactly; under non-uniform scaling the atoms stay spheres whose radius
  follows the volume-equivalent scale.
- *Frame Structure* button (controller Inspector): frames this viewer together
  with every other loaded viewer in the scene. Framing is manual by design —
  loading and rebuilds never move the camera.
- Generated nodes carry `HideFlags.DontSave` (never serialized into the
  scene), so `Object.FindObjectsOfType` will not see them — drive the
  hierarchy through the controller API (`GetSubunit`, `Renderer`) or walk it
  from the scene root; `Resources.FindObjectsOfTypeAll` does see them.
- Names come from the PDB COMPND records ("ATP SYNTHASE SUBUNIT ALPHA, …" →
  `alpha_A`); chains without a COMPND name fall back to `chain_X`.
- The molecular surface is a single fused mesh — it renders in Surface mode but
  does not follow per-subunit animation yet.

## Requirements & notes

- Unity 2022.3, URP 14. The impostor shaders need `#pragma target 4.5`
  (structured buffers) and the surface shaders `3.5` (vertex-id texture lookups)
  — no support for GLES2.
- mmCIF notes: chain identity uses `auth_asym_id` (matches legacy PDB chains);
  subunit names come from `_entity.pdbx_description` (loop **or** key-value form);
  only the first `pdbx_PDB_model_num` of NMR ensembles is loaded.
- **Shadows.** Space-fill atoms receive the key light's cascaded shadows and,
  while solid, cast them: the opaque shader has a `ShadowCaster` pass that
  writes the ray-cast sphere depth into the shadow maps. The lookup on the atoms
  is sphere-aware — each fetch is compared against the nearer to the light of
  the lit point's own depth and the sphere's own wall among the texels the
  fetch covers — so an atom never shades itself (a shadow texel is wide next to
  an atom's curvature, and the usual bias does not cover it) while everything
  standing in front of the lit point still counts; where the sphere's wall is
  nowhere nearer than the lit point this is URP's own lookup. The molecular
  surface casts and receives the way Lit does — a `ShadowCaster` pass and URP's
  own lookup — and the light's usual bias is enough for it: on the 6J5J surface,
  checked pixel by pixel against ray casts under three light directions (one
  of them raking across it), of 148,000 lit pixels whose way to the light is
  clear one kept less than 97% of its light with the shadows on. Caveats:
  the additional shadow-casting light and, on atoms, the screen-space shadow
  path (Forward+) use URP's plain lookup, under which an atom may shade itself a
  little; faded chains (Shell Alpha below 1) receive but never cast — the atoms
  by design, the ribbons because Shell Alpha below 1 puts their material on
  URP's transparent path, and transparent-path objects are left out of the
  shadow maps (0.957 is enough to lose every ribbon shadow); a faded surface
  (Surface Alpha below 1) is on that path too — it receives, and casts nothing;
  cartoon meshes cast and receive while opaque.
- For **builds**, add the Molecular Viewer shaders to *Project Settings >
  Graphics > Always Included Shaders* (Shader.Find at runtime).
- Cartoon uses polymer backbone (CA/O) only; ligand atoms (HETATM) appear in
  spacefill mode and are hidden in cartoon/surface modes.
- An atom vanishes only once the camera is inside its sphere (its front surface
  is then behind the camera). Up to that point the silhouette stays whole, even
  with the atom's centre nearer than the camera's near clip plane.
- Element-CPK vertex colors on the molecular surface mottle at high atom density
  (neighboring vertices alternate C/O/N) — chain colors read much cleaner; both
  are supported at generation time.
- Bond rendering (ball-and-stick) is planned; legacy PDB stores no polymer
  connectivity, so it requires distance-based bond inference.

## Public API sketch

```csharp
var pdb = await PdbLoader.LoadFromStreamingAssetsAsync("6J5J.pdb");
var viewer = new MoleculeRenderer(transform, scale: 0.1f);
viewer.Load(pdb);              // builds buffers + cartoon meshes
viewer.Mode = MoleculeRenderer.RenderMode.Surface;
viewer.SetSurfaceMesh(prebuiltMesh);
viewer.SetChainFocus("G", shellAlpha: 0.25f);   // fade everything but chain G
viewer.Coloring = MoleculeRenderer.ColorMode.Chain;
viewer.SasaAO = true;          // burial AO (Shrake-Rupley, probe 1.4 Å by default)
viewer.AtomShadows = false;    // solid atoms stop casting; they keep receiving
// per frame: viewer.UpdateRender();
```

## Licenses

The code is released under the **MIT** license (see `LICENSE`); the sample and
test data keeps its own:

- **PDB entries** (`6J5J` in the samples, `1CRN` in the test fixtures):
  archive data files are released under the **CC0 1.0 Universal**
  public-domain dedication — free to redistribute, no conditions; crediting
  the depositors is encouraged. 6J5J: Gu, J., et al. *Science* **364**, 1068
  (2019), doi:10.1126/science.aaw4852. 1CRN: Teeter, M. M. *PNAS* **81**,
  6014 (1984).
- **AlphaFold model** (test fixture `AF-P01308-F1-model_v6.cif`): the
  unmodified predicted model for UniProt P01308 from the AlphaFold Protein
  Structure Database, used under the **Creative Commons Attribution 4.0
  International (CC BY 4.0)** license. AlphaFold DB: Varadi, M., et al.
  *AlphaFold Protein Structure Database in 2024.* Nucleic Acids Research
  **52**, D368 (2024), doi:10.1093/nar/gkad1011.
- **MDAnalysis test data** (`cobrotoxin.pdb`, `cobrotoxin.xtc` — in the
  samples and the test fixtures): redistributed unmodified from the
  MDAnalysis test suite under the **GNU Lesser General Public License,
  version 2.1 or later**; these files keep that license.

## Tests

63 EditMode tests: legacy PDB parsing (fixed-column, secondary-structure
mapping, element fallback, centering/scaling), mmCIF parsing (synthetic,
real 1CRN/AlphaFold fixtures, **6J5J.cif ↔ 6J5J.pdb cross-validation**,
loader auto-detection), **XTC trajectory decoding** (real cobrotoxin fixture:
all frames decode, atoms move between frames, topology↔trajectory serial
mapping), cartoon mesh validity, chain alphas, SASA burial AO (accessibility
factors, surface burial), subunit hierarchy (names, root transform, radii and
bounds under scale, manual framing), chain FASTA export and residue
highlighting, surface building (mesh validity, finiteness, **winding
consistency on a convex blob**, color smoothing), the **atom impostor
geometry on the GPU** (skipped without a graphics device): the quad-sizing
function runs in a compute kernel and must match a brute-force reference both
ways — never smaller than the visible silhouette, never larger than it beyond
documented slack — over structured and 200 randomized placements around the
camera; a sphere drawn through the real shader is compared pixel for pixel
with the analytic sphere test, far away, two radii away, off-axis, with its
center in front of the near clip plane, from inside, beside and behind it;
under an orthographic camera it covers exactly its disc; and where two atoms
overlap the nearer surface is the one drawn. **Atom shadows on the GPU**: the
shadow caster's depth is checked against an analytic reference under a
directional and a punctual light, bias included; and through a real URP camera,
next to Lit geometry and a light that casts, atoms must cast onto other
objects, receive from them, shade each other across cascade borders, never
shade themselves (hard shadows and every soft filter width, down to atoms a
few texels wide), and leave a lit surface untouched by a neighbour that stands
behind it. **Surface shadows on the GPU**: the surface must cast onto other
objects, receive from them (the opaque and the transparent shader), never
shade a lone sphere (hard shadows and every soft filter width), and on a
built bumpy surface — every lit pixel's way to the light ray-cast against the
mesh — shade itself only where something stands in front, losing no light
elsewhere.


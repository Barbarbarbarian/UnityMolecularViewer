# Molecular Viewer samples

Importable sample data for a reproducible demo scene. `Samples~` is hidden
from Unity's importer by design (the trailing `~`); copy what you need.

## Try it in 5 minutes

1. Copy `pdb/*.pdb` (and `.cif`/`.xtc` if you want both formats / trajectory
   playback) into `<your project>/Assets/StreamingAssets/Pdb/`.
2. Menu **Tools > Molecular Viewer > Build Viewer Scene** — creates a scene
   with a `MoleculeViewerController` loading `6J5J.pdb` (38k atoms, ATP
   synthase from the RCSB PDB).
3. Toggle things on the controller: representations (spacefill / cartoon /
   surface via Tools menu pre-build), element/chain coloring, focus
   transparency (*Opaque Chains* = `G` keeps the γ rotor opaque), SSAO +
   SASA burial AO, per-subunit overrides.

## Data provenance and licenses

- `6J5J.pdb` / `6J5J.cif` — the mammalian (porcine, *Sus scrofa*) E-state
  ATP synthase by cryo-EM, straight from the RCSB PDB; waters stripped on
  load (keep-hydrogens off). PDB archive data files are released under the
  **CC0 1.0 Universal** public-domain dedication — free to redistribute, no
  conditions; crediting the depositors is encouraged: Gu, J., Zhang, L.,
  Zong, S., Guo, R., et al. *Cryo-EM structure of the mammalian ATP synthase
  tetramer bound with inhibitory protein IF1.* Science **364**, 1068 (2019),
  doi:10.1126/science.aaw4852.
- `cobrotoxin.pdb` + `cobrotoxin.xtc` — cobrotoxin structure with a short
  MD trajectory for playback testing (GROMACS XTC, bit-exact decode). Both
  are redistributed unmodified from the MDAnalysis test suite and keep its
  license (GNU LGPL v2.1 or later); see *Data licenses* in the package
  README.

Text formats, ~9 MB total; no LFS needed.

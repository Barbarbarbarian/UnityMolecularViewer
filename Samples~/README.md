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

## Data provenance

- `6J5J.pdb` / `6J5J.cif` — bovine ATP synthase (Gu, Zhou et al. 2019),
  downloaded from RCSB; waters stripped on load (keep-hydrogens off).
- `cobrotoxin.pdb` + `cobrotoxin.xtc` — cobrotoxin structure with a short
  MD trajectory for playback testing (GROMACS XTC, bit-exact decode).

Text formats, ~9 MB total; no LFS needed.

// Molecular Viewer — per-subunit display overrides.
//
// Attached to every subunit node the renderer creates. Field values are the
// live view; the owning controller persists them (keyed by chain id) and
// writes them back after rebuilds — the subunit nodes themselves are
// runtime-only (HideFlags.DontSave) and never serialized.

using UnityEngine;

namespace MolecularViewer
{
    [AddComponentMenu("Molecular Viewer/Subunit Display (auto-managed)")]
    [DisallowMultipleComponent]
    public class SubunitDisplay : MonoBehaviour
    {
        public enum ModeOverride
        {
            UseViewer = 0,   // follow the controller's render mode
            Spacefill = 1,
            Cartoon = 2
        }

        [Tooltip("Per-subunit representation override (Surface is viewer-wide: the fused mesh cannot be split)")]
        public ModeOverride modeOverride = ModeOverride.UseViewer;

        [Tooltip("Per-subunit opacity override. -1 = follow the viewer's chain-alpha settings")]
        [Range(-1f, 1f)] public float alphaOverride = -1f;
    }
}

// Molecular Viewer — edit-mode player-loop driver.
//
// ExecuteAlways Update() lives in the player loop, which an unfocused/idle
// editor doesn't tick — so the controller would never load (or play
// trajectories) in edit mode. This driver keeps one player-loop update queued
// whenever a viewer needs ticks (loading, self-healing rebuild, or trajectory
// playback) and goes idle otherwise, so an idle editor burns no CPU.

using UnityEditor;
using UnityEngine;

namespace MolecularViewer.EditorCode
{
    [InitializeOnLoad]
    static class MoleculeViewerEditorDriver
    {
        static MoleculeViewerEditorDriver() => EditorApplication.update += Drive;

        static void Drive()
        {
            if (Application.isPlaying) return;
            bool anyViewer = false;
            foreach (var ctrl in Object.FindObjectsOfType<MoleculeViewerController>())
            {
                if (ctrl == null || !ctrl.isActiveAndEnabled) continue;
                anyViewer = true;
                if (ctrl.NeedsEditModeTicks)
                {
                    ctrl.EditorTick(); // logic stepping — the editor loop never throttles
                }
            }
            if (anyViewer)
            {
                // render submission happens in the viewer's Update (player loop);
                // queue one player-loop tick so the Scene view keeps seeing the molecule
                EditorApplication.QueuePlayerLoopUpdate();
            }
        }
    }
}

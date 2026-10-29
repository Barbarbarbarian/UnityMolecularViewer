// Molecular Viewer — editor-side driver.
//
// Two jobs in edit mode:
//  1. Logic: EditorApplication.update ticks every viewer's EditorTick (load
//     stepping, Inspector-value sync, trajectory frames) — the editor loop never
//     throttles, unlike the player loop.
//  2. Rendering: RenderPipelineManager.beginCameraRendering commits the draw —
//     it fires exactly when a Scene/Game view actually renders, so submissions
//     and repaints are always in sync (RenderPrimitives is immediate-mode; a
//     player-loop Update submission would never be consumed by a later repaint).
// Scene views are repainted only when a viewer reports visual change, so an
// otherwise idle editor burns no CPU.

using UnityEditor;
using UnityEngine;

namespace MolecularViewer.EditorCode
{
    [InitializeOnLoad]
    static class MoleculeViewerEditorDriver
    {
        static MoleculeViewerEditorDriver()
        {
            EditorApplication.update += DriveLogic;
        }

        static void DriveLogic()
        {
            if (Application.isPlaying) return;
            bool anyViewer = false;
            foreach (var ctrl in Object.FindObjectsOfType<MoleculeViewerController>())
            {
                if (ctrl == null || !ctrl.isActiveAndEnabled) continue;
                anyViewer = true;
                ctrl.EditorTick(); // load stepping, Inspector sync, trajectory frames
            }
            if (anyViewer)
            {
                // drive one player-loop iteration: runs the viewers' Update, where
                // Graphics.RenderPrimitives submissions are consumed by the pipeline
                // (the unfocused/idle editor wouldn't tick the player loop otherwise)
                EditorApplication.QueuePlayerLoopUpdate();
                // the Game view renders with the player loop, but the Scene view only
                // repaints when asked — ask every tick while a molecule is on screen
                SceneView.RepaintAll();
            }
        }
    }
}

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
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace MolecularViewer.EditorCode
{
    [InitializeOnLoad]
    static class MoleculeViewerEditorDriver
    {
        static MoleculeViewerEditorDriver()
        {
            EditorApplication.update += DriveLogic;
            RenderPipelineManager.beginCameraRendering += CommitDraws;
        }

        static void DriveLogic()
        {
            if (Application.isPlaying) return;
            bool visualsChanged = false;
            foreach (var ctrl in Object.FindObjectsOfType<MoleculeViewerController>())
            {
                if (ctrl == null || !ctrl.isActiveAndEnabled) continue;
                visualsChanged |= ctrl.EditorTick();
            }
            if (visualsChanged)
                SceneView.RepaintAll();
        }

        static void CommitDraws(ScriptableRenderContext context, Camera camera)
        {
            if (Application.isPlaying) return;
            foreach (var ctrl in Object.FindObjectsOfType<MoleculeViewerController>())
            {
                if (ctrl != null && ctrl.isActiveAndEnabled)
                    ctrl.RenderCommit();
            }
        }
    }
}

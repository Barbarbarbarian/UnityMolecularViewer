// Molecular Viewer — Inspector for MoleculeViewerController: the default fields
// plus the sequence hand-off button (FASTA export feeds BraidKit's phylogeny /
// seq-diff / blast, which then read the written files).

using System.IO;
using UnityEditor;
using UnityEngine;

namespace MolecularViewer.EditorCode
{
    [CustomEditor(typeof(MoleculeViewerController))]
    public class MoleculeViewerControllerEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();

            var ctrl = (MoleculeViewerController)target;
            GUILayout.Space(6);
            EditorGUILayout.LabelField("Framing", EditorStyles.boldLabel);
            if (GUILayout.Button("Frame Structure"))
                ctrl.FitCameraNow();
            if (GUILayout.Button("Submit Atom Draws (background capture prep)"))
            {
                ctrl.Renderer?.UpdateRender();
                Debug.Log("[MolecularViewer] Atom draws submitted — an unfocused editor renders only "
                          + "already-submitted draws, so capture screenshots right after this.");
            }

            GUILayout.Space(6);
            EditorGUILayout.LabelField("Sequence Hand-off", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(ctrl.pdbFileName)))
            {
                if (GUILayout.Button("Export Chain FASTAs…"))
                    ExportChainFastas(ctrl);
            }
        }

        /// <summary>Prefer the live renderer's structure; otherwise parse the controller's
        /// file fresh (works before the first load or after a domain reload).</summary>
        void ExportChainFastas(MoleculeViewerController ctrl)
        {
            PdbStructure pdb = null;
            string prefix = Path.GetFileNameWithoutExtension(ctrl.pdbFileName);
            if (ctrl.Renderer != null && ctrl.Renderer.Structure != null)
                pdb = ctrl.Renderer.Structure;
            if (pdb == null && !string.IsNullOrEmpty(ctrl.pdbFileName))
            {
                string path = PdbLoader.StreamingAssetsPath(ctrl.pdbFileName);
                if (File.Exists(path)) pdb = PdbLoader.LoadFromFile(path);
            }
            if (pdb == null)
            {
                Debug.LogWarning("[MolecularViewer] Export Chain FASTAs: no structure available "
                                 + "(keep the PDB under StreamingAssets/Pdb and let the viewer load it).");
                return;
            }

            string dir = EditorUtility.SaveFolderPanel("Export chain FASTAs to", Application.dataPath, "ChainFastas");
            if (string.IsNullOrEmpty(dir)) return;
            var paths = pdb.WriteChainFastas(dir, prefix);
            Debug.Log($"[MolecularViewer] FASTA_EXPORT {paths.Count} chains -> {dir}\n" + string.Join("\n", paths));
            if (paths.Count > 0) EditorUtility.RevealInFinder(paths[0]);
        }
    }
}

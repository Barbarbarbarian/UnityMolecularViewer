// Molecular Viewer — editor menu: builds a ready-to-use viewer scene and
// generates cached molecular surface mesh assets.

using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace MolecularViewer.EditorCode
{
    static class MoleculeViewerMenu
    {
        const string DefaultPdb = "6J5J.pdb";
        const string ScenePath = "Assets/Scenes/MoleculeViewer.unity";
        const string SurfaceDir = "Assets/MoleculeSurfaces";

        [MenuItem("Tools/Molecular Viewer/Build Viewer Scene")]
        static void BuildViewerScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            var go = new GameObject("MoleculeViewer");
            go.AddComponent<MoleculeViewerController>();

            // frame the camera on the default structure if it is present
            string pdbPath = PdbLoader.StreamingAssetsPath(DefaultPdb);
            if (File.Exists(pdbPath))
            {
                var pdb = PdbLoader.LoadFromFile(pdbPath);
                float scale = 0.1f;
                var extents = pdb.Bounds.extents * scale;
                var bounds = new Bounds(Vector3.zero, extents * 2f + Vector3.one * 0.001f);
                MoleculeRenderer.FitCameraTo(Camera.main, bounds);
            }
            else
            {
                Debug.LogWarning($"[MolecularViewer] '{DefaultPdb}' not found under StreamingAssets/Pdb — " +
                                 "copy a PDB file there before entering play mode.");
            }

            Directory.CreateDirectory("Assets/Scenes");
            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log($"[MolecularViewer] Viewer scene saved to {ScenePath} (loads {DefaultPdb}).");
        }

        [MenuItem("Tools/Molecular Viewer/Export Chain FASTAs")]
        static void ExportChainFastas()
        {
            // prefer a live viewer's structure; otherwise parse the first viewer's file fresh
            PdbStructure pdb = null;
            string prefix = "structure";
            foreach (var ctrl in Object.FindObjectsOfType<MoleculeViewerController>(true))
            {
                if (ctrl.Renderer != null && ctrl.Renderer.Structure != null)
                {
                    pdb = ctrl.Renderer.Structure;
                    prefix = Path.GetFileNameWithoutExtension(ctrl.pdbFileName);
                    break;
                }
            }
            if (pdb == null && Object.FindObjectOfType<MoleculeViewerController>(true) is { } fallback
                && !string.IsNullOrEmpty(fallback.pdbFileName))
            {
                string path = PdbLoader.StreamingAssetsPath(fallback.pdbFileName);
                if (File.Exists(path))
                {
                    pdb = PdbLoader.LoadFromFile(path);
                    prefix = Path.GetFileNameWithoutExtension(fallback.pdbFileName);
                }
            }
            if (pdb == null)
            {
                Debug.LogWarning("[MolecularViewer] Export Chain FASTAs: no viewer with a loaded structure found "
                                 + "(let one finish loading, or keep its PDB under StreamingAssets/Pdb).");
                return;
            }

            string dir = EditorUtility.SaveFolderPanel("Export chain FASTAs to", Application.dataPath, "ChainFastas");
            if (string.IsNullOrEmpty(dir)) return;
            var paths = pdb.WriteChainFastas(dir, prefix);
            Debug.Log($"[MolecularViewer] FASTA_EXPORT {paths.Count} chains -> {dir}\n" + string.Join("\n", paths));
            if (paths.Count > 0) EditorUtility.RevealInFinder(paths[0]);
        }

        [MenuItem("Tools/Molecular Viewer/Generate Surface Asset")]
        static void GenerateSurfaceAsset()
        {
            string pdbDir = Path.Combine(Application.streamingAssetsPath, "Pdb");
            string pdbPath = EditorUtility.OpenFilePanel("Pick a structure file (PDB / mmCIF)", pdbDir, "pdb,cif");
            if (string.IsNullOrEmpty(pdbPath)) return;
            GenerateSurfaceAssetFrom(pdbPath);
        }

        /// <summary>Async surface generation from a PDB path (menu + UCMD entry point).
        /// Runs on a worker thread; completion is logged with the "SURFACE_DONE" marker.</summary>
        public static void GenerateSurfaceAssetFrom(string pdbPath, SurfaceBuildParams buildParams = null)
        {
            var pdb = PdbLoader.LoadFromFile(pdbPath);
            buildParams = buildParams ?? new SurfaceBuildParams(); // CPK vertex colors, defaults tuned on 6J5J
            var task = Task.Run(() => MolecularSurfaceBuilder.Build(pdb, 0.1f, buildParams));
            string moleculeName = Path.GetFileNameWithoutExtension(pdbPath);
            EditorUtility.DisplayProgressBar("Molecular Viewer", $"Building surface for {moleculeName}…", 0.5f);

            EditorApplication.update += Poll;
            void Poll()
            {
                if (!task.IsCompleted)
                {
                    EditorUtility.DisplayProgressBar("Molecular Viewer",
                        $"Building surface for {moleculeName}…", 0.5f);
                    return;
                }
                EditorApplication.update -= Poll;
                EditorUtility.ClearProgressBar();

                if (task.IsFaulted)
                {
                    Debug.LogError($"[MolecularViewer] Surface build failed: {task.Exception?.GetBaseException()}");
                    return;
                }

                var result = task.Result;
                Directory.CreateDirectory(SurfaceDir);
                string assetPath = AssetDatabase.GenerateUniqueAssetPath(
                    $"{SurfaceDir}/{moleculeName}_surface.asset");
                var mesh = MolecularSurfaceBuilder.CreateMesh(result, $"{moleculeName}_surface");
                AssetDatabase.CreateAsset(mesh, assetPath);
                AssetDatabase.SaveAssets();
                EditorGUIUtility.PingObject(mesh);
                Debug.Log($"[MolecularViewer] SURFACE_DONE {assetPath} — " +
                          $"{result.QuadCount} quads, {result.Positions.Length} verts, {result.BuildMs:F0} ms " +
                          $"(grid {result.GridCells} cells). Assign it to MoleculeViewerController.Surface Mesh " +
                          "and switch Render Mode to Surface.");
            }
        }
    }
}

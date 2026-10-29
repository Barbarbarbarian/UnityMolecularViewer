// Molecular Viewer — scene-facing component: loads a PDB from StreamingAssets
// and drives a MoleculeRenderer every frame.
//
// ExecuteAlways: the molecule renders in the Scene/Game views in EDIT mode too
// (no Play required). The live instance is not serializable, so it tears down
// on disable/domain-reload and rebuilds lazily from Update — self-healing
// across play-mode transitions and script recompiles.

using System.Collections;
using System.Threading.Tasks;
using UnityEngine;

namespace MolecularViewer
{
    [ExecuteAlways]
    [AddComponentMenu("Molecular Viewer/Molecule Viewer Controller")]
    [DisallowMultipleComponent]
    public class MoleculeViewerController : MonoBehaviour
    {
        [Header("Data (Assets/StreamingAssets/Pdb/)")]
        public string pdbFileName = "6J5J.pdb";
        public bool keepHydrogens = false;

        [Header("Display")]
        public MoleculeRenderer.RenderMode renderMode = MoleculeRenderer.RenderMode.Spacefill;
        public MoleculeRenderer.ColorMode colorMode = MoleculeRenderer.ColorMode.Element;
        [Tooltip("Å → scene units factor (0.1 = nm scale)")]
        public float scale = 0.1f;
        public bool autoFitCameraOnLoad = true;

        [Header("Focus Transparency")]
        [Tooltip("Comma-separated chain ids kept opaque (e.g. \"G\" = ATP synthase rotor). Empty = all opaque.")]
        public string opaqueChains = "";
        [Tooltip("Alpha applied to every chain NOT listed in Opaque Chains")]
        [Range(0.05f, 1f)] public float shellAlpha = 1f;

        [Header("Surface (pre-built via Tools > Molecular Viewer > Generate Surface Asset)")]
        public Mesh surfaceMesh;
        [Range(0.05f, 1f)] public float surfaceAlpha = 1f;

        [Header("Trajectory (MD playback)")]
        [Tooltip("GROMACS XTC file in StreamingAssets/Pdb/. Atom count must cover the "
                 + "structure; hydrogens are kept automatically so trajectory indices align.")]
        public string trajectoryFileName = "";
        [Range(1, 60)] public int trajectoryFps = 15;
        public bool trajectoryPlaying = true;

        [Header("Ambient Occlusion")]
        [Tooltip("Stylized baked neighbor-density AO. The recommended AO source is URP SSAO (renderer feature).")]
        public bool densityAO = false;

        public MoleculeRenderer Renderer { get; private set; }
        public bool IsLoading { get; private set; }
        public int TrajectoryFrame { get; private set; } = -1;
        public int TrajectoryFrameCount => _trajectory?.FrameCount ?? 0;

        /// <summary>Subunit GameObject by chain id (for animation scripts), or null.</summary>
        public GameObject GetSubunit(char chainId) => Renderer?.GetSubunit(chainId);

        Task<PdbStructure> _loadTask;
        string _lastAttemptedFile;
        XtcReader _trajectory;
        float _frameTimer;
        double _lastEditorTick;
        float _lastKickTime = -10f;

        string _lastOpaqueChains;
        float _lastShellAlpha = -1f;

        void OnDisable()
        {
            // fires on play transitions, domain reloads and scene teardown — tear the
            // live instance down; Update re-kicks the load when we come back (self-healing)
            _loadTask = null;
            _trajectory?.Dispose();
            _trajectory = null;
            Renderer?.Dispose();
            Renderer = null;
            IsLoading = false;
        }

        void Update()
        {
            if (Application.isPlaying)
            {
                StepLogic(Time.deltaTime);
                SyncSettings(force: false);
                Renderer?.UpdateRender(); // play mode: submit in the player loop
            }
            // edit mode: logic runs via EditorTick (editor driver) and rendering via
            // RenderPipelineManager.beginCameraRendering (editor driver) — see above
        }

        /// <summary>Advance load/playback state in edit mode (editor driver). Returns
        /// true when something visually changed and views should repaint.</summary>
        public bool EditorTick()
        {
            if (Application.isPlaying) return false;
            float dt = (float)(UnityEditor.EditorApplication.timeSinceStartup - _lastEditorTick);
            _lastEditorTick = UnityEditor.EditorApplication.timeSinceStartup;
            int before = VisualStateStamp();
            StepLogic(Mathf.Clamp(dt, 0f, 0.1f));
            SyncSettings(force: false); // pick up Inspector edits
            return before != VisualStateStamp();
        }

        int VisualStateStamp()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + (Renderer != null ? Renderer.SubunitCount : 0);
                hash = hash * 31 + (IsLoading ? 1 : 0);
                hash = hash * 31 + (TrajectoryFrame + 1);
                hash = hash * 31 + (int)renderMode;
                hash = hash * 31 + (int)colorMode;
                hash = hash * 31 + opaqueChains.GetHashCode();
                hash = hash * 31 + (int)(shellAlpha * 100);
                hash = hash * 31 + (densityAO ? 1 : 0);
                return hash;
            }
        }

        /// <summary>Submit the immediate-mode draws for the current render pipeline
        /// pass. Called by the editor driver per rendering camera in edit mode; play
        /// mode submits from Update instead.</summary>
        public void RenderCommit()
        {
            if (Application.isPlaying) return;
            Renderer?.UpdateRender();
        }

        void StepLogic(float deltaTime)
        {
            if (Renderer == null && !IsLoading && isActiveAndEnabled)
            {
                // retry on file-name change, or periodically — editor lifecycle events
                // (serialization, Inspector refreshes) can drop the live task between
                // ticks, and a stale _lastAttemptedFile must not wedge the viewer
                if (_loadTask == null && (_lastAttemptedFile != pdbFileName ||
                    Time.realtimeSinceStartup - _lastKickTime > 3f))
                {
                    bool withHydrogens = keepHydrogens || !string.IsNullOrEmpty(trajectoryFileName);
                    _loadTask = PdbLoader.LoadFromStreamingAssetsAsync(pdbFileName, withHydrogens);
                    _lastAttemptedFile = pdbFileName;
                    _lastKickTime = Time.realtimeSinceStartup;
                    IsLoading = true;
                }
            }

            if (_loadTask != null && _loadTask.IsCompleted)
            {
                var finished = _loadTask;
                _loadTask = null;
                FinishLoad(finished);
            }

            if (_trajectory != null && trajectoryPlaying && Renderer != null)
            {
                _frameTimer += deltaTime;
                float interval = 1f / Mathf.Max(1, trajectoryFps);
                while (_frameTimer >= interval)
                {
                    _frameTimer -= interval;
                    TrajectoryFrame = (TrajectoryFrame + 1) % _trajectory.FrameCount;
                    ApplyTrajectoryFrame(TrajectoryFrame);
                }
            }
        }

        void FinishLoad(Task<PdbStructure> task)
        {
            IsLoading = false;
            if (task.IsFaulted || task.Result == null)
            {
                Debug.LogError($"[MolecularViewer] Failed to load '{pdbFileName}': {task.Exception?.GetBaseException()?.Message}");
                return; // Update retries when the file name changes
            }

            var renderer = new MoleculeRenderer(transform, scale);
            renderer.Load(task.Result);
            renderer.SetSurfaceMesh(surfaceMesh);
            Renderer = renderer;

            if (!string.IsNullOrEmpty(trajectoryFileName))
            {
                try
                {
                    _trajectory = new XtcReader(PdbLoader.StreamingAssetsPath(trajectoryFileName));
                    // the trajectory may carry atoms the structure skipped (waters, H) —
                    // every structure atom must map into the frame via its serial
                    int maxSerial = 0;
                    foreach (var atom in renderer.Structure.Atoms)
                        maxSerial = Mathf.Max(maxSerial, atom.Serial);
                    if (maxSerial > _trajectory.AtomCount)
                    {
                        Debug.LogError($"[MolecularViewer] Trajectory '{trajectoryFileName}' has {_trajectory.AtomCount} atoms " +
                                       $"but '{pdbFileName}' references serial {maxSerial} — playback disabled.");
                        _trajectory.Dispose();
                        _trajectory = null;
                    }
                    else
                    {
                        ApplyTrajectoryFrame(0);
                    }
                }
                catch (System.Exception e)
                {
                    Debug.LogError($"[MolecularViewer] Failed to open trajectory '{trajectoryFileName}': {e.Message}");
                }
            }

            SyncSettings(force: true);
            if (autoFitCameraOnLoad)
                MoleculeRenderer.FitCameraTo(Camera.main, renderer.WorldBounds);
#if UNITY_EDITOR
            if (!Application.isPlaying)
                UnityEditor.SceneView.RepaintAll(); // show the molecule in the Scene view immediately
#endif
        }

        void ApplyTrajectoryFrame(int frame)
        {
            var data = _trajectory.ReadFrame(frame);
            TrajectoryFrame = frame;
            var positions = new Vector3[data.PositionsNm.Length];
            const float nmToAngstrom = 10f;
            for (int i = 0; i < positions.Length; i++)
                positions[i] = data.PositionsNm[i] * nmToAngstrom;
            Renderer.SetAtomPositions(positions);
        }

        void LateUpdate() { } // rendering happens in Update; kept for clarity

        void SyncSettings(bool force)
        {
            var r = Renderer;
            if (r == null) return; // editor ticks may run before/after the live instance exists
            if (r.Mode != renderMode) r.Mode = renderMode;
            if (r.Coloring != colorMode) r.Coloring = colorMode;
            if (r.DensityAO != densityAO) r.DensityAO = densityAO;
            if (!Mathf.Approximately(r.SurfaceAlpha, surfaceAlpha)) r.SurfaceAlpha = surfaceAlpha;
            if (force || _lastOpaqueChains != opaqueChains || !Mathf.Approximately(_lastShellAlpha, shellAlpha))
            {
                r.SetChainFocus(opaqueChains, shellAlpha);
                _lastOpaqueChains = opaqueChains;
                _lastShellAlpha = shellAlpha;
            }
        }

        void OnDestroy()
        {
            _trajectory?.Dispose();
            _trajectory = null;
            Renderer?.Dispose();
            Renderer = null;
        }
    }
}

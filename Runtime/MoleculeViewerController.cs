// Molecular Viewer — scene-facing component: loads a PDB from StreamingAssets
// and drives a MoleculeRenderer every frame.

using System.Collections;
using UnityEngine;

namespace MolecularViewer
{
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
        [Tooltip("GROMACS XTC file in StreamingAssets/Pdb/. Atom count must match the "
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

        string _lastOpaqueChains;
        float _lastShellAlpha = -1f;
        XtcReader _trajectory;
        float _frameTimer;

        IEnumerator Start()
        {
            IsLoading = true;
            // trajectories index every atom including hydrogens — keep them when playing one
            bool withHydrogens = keepHydrogens || !string.IsNullOrEmpty(trajectoryFileName);
            var loadTask = PdbLoader.LoadFromStreamingAssetsAsync(pdbFileName, withHydrogens);
            while (!loadTask.IsCompleted) yield return null;

            if (loadTask.IsFaulted || loadTask.Result == null)
            {
                Debug.LogError($"[MolecularViewer] Failed to load '{pdbFileName}': {loadTask.Exception?.GetBaseException()?.Message}");
                IsLoading = false;
                yield break;
            }

            var renderer = new MoleculeRenderer(transform, scale);
            renderer.Load(loadTask.Result);
            renderer.SetSurfaceMesh(surfaceMesh);
            Renderer = renderer;

            if (!string.IsNullOrEmpty(trajectoryFileName))
            {
                var trajPath = PdbLoader.StreamingAssetsPath(trajectoryFileName);
                try
                {
                    _trajectory = new XtcReader(trajPath);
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

            IsLoading = false;

            SyncSettings(force: true);
            if (autoFitCameraOnLoad)
                MoleculeRenderer.FitCameraTo(Camera.main, renderer.WorldBounds);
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

        void LateUpdate()
        {
            if (Renderer == null) return;
            SyncSettings(force: false);

            if (_trajectory != null && trajectoryPlaying)
            {
                _frameTimer += Time.deltaTime;
                float interval = 1f / Mathf.Max(1, trajectoryFps);
                while (_frameTimer >= interval)
                {
                    _frameTimer -= interval;
                    TrajectoryFrame = (TrajectoryFrame + 1) % _trajectory.FrameCount;
                    ApplyTrajectoryFrame(TrajectoryFrame);
                }
            }
            Renderer.UpdateRender();
        }

        void SyncSettings(bool force)
        {
            var r = Renderer;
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
            Renderer?.Dispose();
            _trajectory?.Dispose();
        }
    }
}

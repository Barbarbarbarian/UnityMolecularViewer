// Molecular Viewer — scene-facing component: loads a PDB from StreamingAssets
// and drives a MoleculeRenderer every frame.
//
// ExecuteAlways: the molecule renders in the Scene/Game views in EDIT mode too
// (no Play required). The live instance is not serializable, so it tears down
// on disable/domain-reload and rebuilds lazily from Update — self-healing
// across play-mode transitions and script recompiles.

using System.Collections;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace MolecularViewer
{
    [Serializable]
    public class SubunitOverrideRecord
    {
        public string chainId = "";
        public int mode = 0;    // SubunitDisplay.ModeOverride as int
        public float alpha = -1f;
    }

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

        [Header("Focus Transparency")]
        [Tooltip("Comma-separated chain ids kept opaque (e.g. \"G\" = ATP synthase rotor). Empty = all opaque.")]
        public string opaqueChains = "";
        [Tooltip("Alpha applied to every chain NOT listed in Opaque Chains. Anything below 1 also takes the faded "
                 + "parts off the opaque path: they stop casting shadows (ribbons and atoms alike) and SSAO skips them.")]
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

        [Header("SSAO (URP Renderer Feature: screen-space crevices on opaque geometry)")]
        [Tooltip("SSAO radius in world units — written to the SSAO feature in the URP renderer assets (persists). "
                 + "Applies to OPAQUE geometry only: Shell Alpha below 1 puts atoms and ribbons on the transparent "
                 + "path, which SSAO skips. ~0.3 suits atoms; the smooth molecular surface needs ~1–2.")]
        public float ssaoRadius = 0.35f;
        [Tooltip("SSAO darkening strength (0 = off)")]
        [Range(0f, 4f)] public float ssaoIntensity = 0.5f;

        [Header("Burial AO (SASA: atoms + molecular surface)")]
        [Tooltip("Shrake-Rupley burial AO: darkens atoms AND the molecular surface where a water probe cannot "
                 + "reach — pockets, clefts and buried interfaces go dark, the exposed outline keeps its color. "
                 + "Baked per atom, so it does not depend on the camera. Ribbons are not affected. "
                 + "Complements SSAO, which shades crevices on screen.")]
        public bool sasaAO = false;
        [Tooltip("SASA: water probe radius (Å). 1.4 ≈ water, the standard")]
        public float sasaProbeRadius = 1.4f;
        [Tooltip("SASA: how strongly fully-buried atoms — and the surface vertices nearest to them — darken "
                 + "(recolors instantly, no rebake)")]
        [Range(0f, 1f)] public float sasaStrength = 0.35f;

        [Header("Shadows (the lights that cast)")]
        [Tooltip("Solid atoms cast shadows — onto each other and whatever lies behind them — for every light "
                 + "that casts. Off saves the shadow pass for large structures on weak GPUs. Atoms keep "
                 + "receiving shadows either way; faded chains never cast (a shell that shaded the payload "
                 + "it reveals would defeat it).")]
        public bool atomShadows = true;

        [Tooltip("Per-subunit display overrides (chain id → mode/alpha). Populated from " +
                 "the SubunitDisplay components on the generated subunit nodes; persisted here.")]
        public List<SubunitOverrideRecord> subunitOverrides = new List<SubunitOverrideRecord>();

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
        int _lastOverrideHash;
        float _lastKickTime = -10f;

        string _lastOpaqueChains;
        float _lastShellAlpha = -1f;
        float _lastSsaoRadius = -1f, _lastSsaoIntensity = -1f;
        float _lastSasaProbe = -1f;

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
                Renderer?.UpdateRender(); // play mode: logic + submit in the player loop
                return;
            }
            // edit mode: rendering MUST happen here (inside the player loop) —
            // Graphics.RenderPrimitives is immediate-mode and only consumed by the
            // render pipeline when submitted during it. The editor driver keeps this
            // loop ticking by queuing player-loop updates while a viewer exists.
            SyncSettings(force: false); // pick up Inspector edits
            Renderer?.UpdateRender();
        }

        /// <summary>Advance load/playback state in edit mode (editor driver).</summary>
        public void EditorTick()
        {
            if (Application.isPlaying) return;
            float dt = (float)(UnityEditor.EditorApplication.timeSinceStartup - _lastEditorTick);
            _lastEditorTick = UnityEditor.EditorApplication.timeSinceStartup;
            StepLogic(Mathf.Clamp(dt, 0f, 0.1f));
            SyncSettings(force: false); // pick up Inspector edits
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
            var records = new List<(char chainId, int mode, float alpha)>(subunitOverrides.Count);
            foreach (var rec in subunitOverrides)
                if (!string.IsNullOrEmpty(rec.chainId))
                    records.Add((rec.chainId[0], rec.mode, rec.alpha));
            renderer.Load(task.Result, records);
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
#if UNITY_EDITOR
            if (!Application.isPlaying)
                UnityEditor.SceneView.RepaintAll(); // show the molecule in the Scene view immediately
#endif
        }

        /// <summary>Frame the structure for the camera (Inspector "Frame Structure" button):
        /// this viewer together with every other loaded viewer in the scene
        /// (see <see cref="MoleculeRenderer.AutoFitBounds"/>). Runs only on explicit call —
        /// loading and rebuilds never touch the camera.</summary>
        public void FitCameraNow(MoleculeRenderer renderer = null)
        {
            renderer = renderer ?? Renderer;
            var cam = Camera.main;
            if (cam == null || renderer == null) return;
            var peers = new List<MoleculeRenderer>();
            foreach (var other in FindObjectsOfType<MoleculeViewerController>())
                if (other != this && other.Renderer != null)
                    peers.Add(other.Renderer);
            MoleculeRenderer.FitCameraTo(cam, MoleculeRenderer.AutoFitBounds(renderer.WorldBounds, peers));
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

            // collect per-subunit overrides from the generated display components into
            // the serialized record list (survives domain reloads and scene saves);
            // records are keyed by chain id (last writer wins across viewers);
            // refresh the renderer only when they actually change
            subunitOverrides.Clear();
            int overrideHash = 0;
            var byChain = new Dictionary<string, SubunitOverrideRecord>();
            foreach (var display in FindObjectsOfType<SubunitDisplay>(true))
            {
                if (display.modeOverride == SubunitDisplay.ModeOverride.UseViewer &&
                    display.alphaOverride < 0f)
                {
                    // default — drop any persisted record for this chain
                    var chainName = display.gameObject.name.Length > 0
                        ? display.gameObject.name.Substring(display.gameObject.name.LastIndexOf('_') + 1)
                        : "";
                    byChain.Remove(chainName);
                    continue;
                }
                var chain = display.gameObject.name.Length > 0
                    ? display.gameObject.name.Substring(display.gameObject.name.LastIndexOf('_') + 1)
                    : "";
                byChain[chain] = new SubunitOverrideRecord
                {
                    chainId = chain,
                    mode = (int)display.modeOverride,
                    alpha = display.alphaOverride
                };
            }
            foreach (var rec in byChain.Values)
            {
                subunitOverrides.Add(rec);
                unchecked
                {
                    overrideHash = overrideHash * 31 + rec.chainId.GetHashCode();
                    overrideHash = overrideHash * 31 + rec.mode;
                    overrideHash = overrideHash * 31 + rec.alpha.GetHashCode();
                }
            }
            if (force || overrideHash != _lastOverrideHash)
            {
                r.RefreshSubunitStates();
                _lastOverrideHash = overrideHash;
            }

            if (r.Mode != renderMode) r.Mode = renderMode;
            if (r.Coloring != colorMode) r.Coloring = colorMode;
            if (r.AtomShadows != atomShadows) r.AtomShadows = atomShadows;
            if (!Mathf.Approximately(r.SurfaceAlpha, surfaceAlpha)) r.SurfaceAlpha = surfaceAlpha;
            SyncAOSettings(r, force);
            if (force || _lastOpaqueChains != opaqueChains || !Mathf.Approximately(_lastShellAlpha, shellAlpha))
            {
                r.SetChainFocus(opaqueChains, shellAlpha);
                _lastOpaqueChains = opaqueChains;
                _lastShellAlpha = shellAlpha;
            }
        }

        /// <summary>Push the two AO parameter sets (URP SSAO, baked SASA) into the
        /// renderer; both recompute lazily on change, tracked separately from the
        /// per-subunit override hash.</summary>
        void SyncAOSettings(MoleculeRenderer r, bool force)
        {
            SanitizeAOInputs(); // covers scripted assigns — OnValidate only sees Inspector edits
            if (force || _lastSsaoRadius != ssaoRadius || !Mathf.Approximately(_lastSsaoIntensity, ssaoIntensity))
            {
#if UNITY_EDITOR
                SsaoSettingsApplier.Apply(ssaoRadius, ssaoIntensity); // writes the URP renderer assets
#endif
                _lastSsaoRadius = ssaoRadius;
                _lastSsaoIntensity = ssaoIntensity;
            }
            if (r.SasaAO != sasaAO) r.SasaAO = sasaAO;
            if (!Mathf.Approximately(r.SasaStrength, sasaStrength)) r.SasaStrength = sasaStrength; // recolor only
            if (force || !Mathf.Approximately(_lastSasaProbe, sasaProbeRadius))
            {
                r.SetSasaProbeRadius(sasaProbeRadius); // rebakes (sync for small structures, async for large)
                _lastSasaProbe = sasaProbeRadius;
            }
        }

        /// <summary>Clamp AO inputs to legal ranges in place — radii have no [Range]
        /// (sane maxima depend on molecule size), so typed/scripted garbage must
        /// not reach the AO math: negative/zero radii break the SSAO shader and
        /// the accessibility spatial hash.</summary>
        void SanitizeAOInputs()
        {
            ssaoRadius = Mathf.Clamp(ssaoRadius, 0.01f, 100f);
            ssaoIntensity = Mathf.Clamp(ssaoIntensity, 0f, 4f);
            sasaProbeRadius = Mathf.Clamp(sasaProbeRadius, 0f, 5f);
            sasaStrength = Mathf.Clamp01(sasaStrength);
        }

        void OnValidate()
        {
            SanitizeAOInputs(); // snap Inspector edits immediately (editor callback)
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

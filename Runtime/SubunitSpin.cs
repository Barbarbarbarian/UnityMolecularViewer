// Molecular Viewer — minimal demo animator: rotates a subunit GameObject around
// an axis, e.g. the ATP synthase γ shaft (chain G) spinning inside the α3β3 head.
// Attach alongside MoleculeViewerController; the subunit hierarchy is built by
// the renderer, so this just drives one node's Transform.

using UnityEngine;

namespace MolecularViewer
{
    [AddComponentMenu("Molecular Viewer/Subunit Spin (demo)")]
    public class SubunitSpin : MonoBehaviour
    {
        [Tooltip("Chain id of the subunit to rotate, e.g. G for the ATP synthase rotor")]
        public string chainId = "G";
        [Tooltip("Rotation axis in the molecule root's local space")]
        public Vector3 axis = Vector3.up;
        public float degreesPerSecond = 90f;
        [Tooltip("Offset the pivot: rotation happens around this molecule-local point")]
        public Vector3 pivot = Vector3.zero;

        Transform _subunit;

        void Start()
        {
            var controller = GetComponent<MoleculeViewerController>();
            if (controller == null)
            {
                Debug.LogError("[MolecularViewer] SubunitSpin needs a MoleculeViewerController on the same GameObject.");
                enabled = false;
                return;
            }
            StartCoroutine(BindWhenLoaded(controller));
        }

        System.Collections.IEnumerator BindWhenLoaded(MoleculeViewerController controller)
        {
            while (controller.Renderer == null) yield return null;
            _subunit = controller.Renderer.GetSubunit(chainId.Length > 0 ? chainId[0] : '\0')?.transform;
            if (_subunit == null)
                Debug.LogError($"[MolecularViewer] SubunitSpin: no subunit with chain id '{chainId}'.");
        }

        void Update()
        {
            if (_subunit == null) return;
            var root = transform;
            var pivotWorld = root.TransformPoint(pivot);
            var axisWorld = root.TransformDirection(axis.normalized);
            _subunit.RotateAround(pivotWorld, axisWorld, degreesPerSecond * Time.deltaTime);
        }
    }
}

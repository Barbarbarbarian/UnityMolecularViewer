// Molecular Viewer — EditMode tests for the manual framing entry point:
// loading and rebuilds never touch the camera; only FitCameraNow does.

using NUnit.Framework;
using UnityEngine;

namespace MolecularViewer.Tests
{
    public class ManualFramingTests
    {
        [Test]
        public void FitCameraNowMovesTheCameraAndFramesTheUnion()
        {
            // the controller swaps in its own tagged camera so Camera.main resolves to the test
            // double, not to the open scene's Main Camera; the scene camera is restored after.
            var sceneCam = GameObject.Find("Main Camera");
            if (sceneCam != null) sceneCam.SetActive(false);
            var camGo = new GameObject("TestMainCamera", typeof(Camera));
            camGo.tag = "MainCamera";
            var cam = camGo.GetComponent<Camera>();
            try
            {
                var ctrlGo = new GameObject("MoleculeTestRoot");
                var ctrl = ctrlGo.AddComponent<MoleculeViewerController>();
                var renderer = new MoleculeRenderer(ctrlGo.transform, 0.1f);
                renderer.Load(PdbStructureTests.ParseText(PdbStructureTests.BuildSyntheticPdb()));

                cam.transform.position = new Vector3(5f, 5f, 5f);
                cam.transform.rotation = Quaternion.identity;
                ctrl.FitCameraNow(renderer);

                Assert.AreNotEqual(new Vector3(5f, 5f, 5f), cam.transform.position, "the fit moves the camera");
                Assert.Greater(cam.farClipPlane, 0f);

                // the fit faces the molecule: the camera-to-molecule direction is the draw direction
                var toMolecule = (Vector3.zero - cam.transform.position).normalized;
                Assert.Greater(Vector3.Dot(cam.transform.forward, toMolecule), 0.9f,
                    "the camera looks toward the molecule after the fit");

                renderer.Dispose();            // GraphicsBuffers first
                Object.DestroyImmediate(ctrlGo);
            }
            finally
            {
                Object.DestroyImmediate(camGo);
                if (sceneCam != null) sceneCam.SetActive(true);
            }
        }
    }
}

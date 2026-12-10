// Molecular Viewer — what the shadow tests render (ImpostorShadowTests, SurfaceShadowTests):
// a real URP pipeline built in memory, a camera whose image maps linearly onto world XY and one
// key light that casts; and the checks that hold a pair of renders against the geometry.

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace MolecularViewer.Tests
{
    /// <summary>Pixel arithmetic shared by the shadow tests: luminance, and a pair of
    /// renders — with and without an occluder — checked against what the geometry says.</summary>
    static class ShadowTestImage
    {
        public static void RequireGraphics()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("no graphics device — nothing can be drawn here");
        }

        public static float Luminance(Color c) => Mathf.Max(c.r, c.g, c.b);

        /// <summary>How far, in pixels, a shadow's edge may sit from where the geometry puts
        /// it in the default scenes. A texel of the shadow map is close to a pixel wide
        /// there, and the map is filtered and biased — and on the atoms read against the
        /// atom's own wall, which lets a shadow's edge slip by the relief of that wall within
        /// a texel — so where a shadow ends is only known to within a few texels. Pixels
        /// nearer than this to a change of verdict are left out of both counts; a scene with
        /// a coarser map takes a wider margin.</summary>
        public const int EdgeMargin = 4;

        /// <summary>Whether every pixel within <paramref name="margin"/> of (x, y) carries
        /// the same verdict as it does.</summary>
        public static bool Settled(int[] verdict, int x, int y, int margin = EdgeMargin)
        {
            int want = verdict[y * ShadowTestScene.Width + x];
            for (int py = y - margin; py <= y + margin; py++)
            {
                if (py < 0 || py >= ShadowTestScene.Height) return false;
                for (int px = x - margin; px <= x + margin; px++)
                {
                    if (px < 0 || px >= ShadowTestScene.Width || verdict[py * ShadowTestScene.Width + px] != want)
                        return false;
                }
            }
            return true;
        }

        /// <summary>Checks one pair of renders of the same pixels — <paramref name="shaded"/>
        /// with an occluder added to the scene, <paramref name="unshaded"/> without — against
        /// the geometry. <paramref name="mustBeShaded"/> returns 1 for a pixel that has to be
        /// darker in the shaded render, -1 for one that must not be, 0 for one that does not
        /// count. "Darker" is holding less than half of the light, which only the key light's
        /// direct term is big enough to lose. Pixels within <paramref name="edgeMargin"/> of a
        /// change of verdict are left out of both counts.</summary>
        public static (int expected, List<string> missed, List<string> invented) CompareShade(
            Color[] unshaded, Color[] shaded, Func<int, int, int> mustBeShaded, int edgeMargin = EdgeMargin)
        {
            var verdict = new int[ShadowTestScene.Width * ShadowTestScene.Height];
            ShadowTestScene.ForEachPixel((x, y, _) => verdict[y * ShadowTestScene.Width + x] = mustBeShaded(x, y));

            int expected = 0;
            var missed = new List<string>();
            var invented = new List<string>();
            ShadowTestScene.ForEachPixel((x, y, _) =>
            {
                int want = verdict[y * ShadowTestScene.Width + x];
                if (want == 0 || !Settled(verdict, x, y, edgeMargin)) return;
                int i = y * ShadowTestScene.Width + x;
                bool measured = Luminance(shaded[i]) < 0.5f * Luminance(unshaded[i]);
                if (want > 0)
                {
                    expected++;
                    if (!measured) missed.Add($"({x}, {y}): {Luminance(shaded[i]):F3} against {Luminance(unshaded[i]):F3}");
                }
                else if (measured)
                {
                    invented.Add($"({x}, {y}): {Luminance(shaded[i]):F3} against {Luminance(unshaded[i]):F3}");
                }
            });
            return (expected, missed, invented);
        }

        /// <summary>The settled pixels the geometry says are lit (<paramref name="verdict"/>
        /// -1 there) that keep less than 97% of their unshadowed light. <see
        /// cref="CompareShade"/> only counts a pixel that lost more than half of it; a
        /// surface that shades itself does so in fainter stripes, which this counts. Returns
        /// how many lit pixels were compared, to tell a passing case from an empty one.</summary>
        public static (int compared, List<string> lost) LitPixelsThatLostLight(
            Color[] unshaded, Color[] shaded, int[] verdict, int margin)
        {
            int compared = 0;
            var lost = new List<string>();
            ShadowTestScene.ForEachPixel((x, y, _) =>
            {
                if (verdict[y * ShadowTestScene.Width + x] != -1 || !Settled(verdict, x, y, margin)) return;
                int i = y * ShadowTestScene.Width + x;
                compared++;
                float ratio = Luminance(shaded[i]) / Mathf.Max(Luminance(unshaded[i]), 1e-4f);
                if (ratio < 0.97f)
                    lost.Add($"({x}, {y}): {ratio:P0} of the unshadowed light, {Luminance(shaded[i]):F3} against {Luminance(unshaded[i]):F3}");
            });
            return (compared, lost);
        }

        public static string WriteImage(string name, Color[] linear, string prefix = "ImpostorShadow")
        {
            var tex = new Texture2D(ShadowTestScene.Width, ShadowTestScene.Height, TextureFormat.RGB24, false, true);
            try
            {
                var pixels = new Color32[linear.Length];
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = new Color(Mathf.Clamp01(linear[i].r), Mathf.Clamp01(linear[i].g), Mathf.Clamp01(linear[i].b)).gamma;
                tex.SetPixels32(pixels);
                string path = Path.Combine(Application.temporaryCachePath, $"{prefix}_{name}.png");
                File.WriteAllBytes(path, tex.EncodeToPNG());
                return path;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }
    }

        /// <summary>A minimal lit scene rendered through a real URP pipeline, built in memory:
        /// black ambient (so light and shade differ as much as they can), one directional key
        /// light, an orthographic camera looking down +Z at the XY plane — world x and y map
        /// linearly onto the image, which is what lets the tests state their expectations pixel
        /// by pixel. Lit geometry is stock URP Lit: the reference the atoms have to agree with.</summary>
        sealed class ShadowTestScene : IDisposable
        {
            // every scene lights from the camera's upper left and slightly from the front, the
            // way a key light is usually placed
            public static readonly Vector3 KeyDirection = new Vector3(0.3f, 0.4f, 1f).normalized;
            public const int Width = 256, Height = 256;
            public const float HalfSize = 5f;                                      // orthographic half-height, world units
            public const float Pixel = 2f * HalfSize / Width;                      // world units per pixel
            public const float CameraZ = -12f;                                    // where the camera sits, on the view axis

            static int s_scenes; // counts scenes, to hand each its own layer

            readonly RenderPipelineAsset _previousPipeline;
            readonly AmbientMode _previousAmbientMode;
            readonly Color _previousAmbientLight;
            readonly float _previousReflectionIntensity;
            readonly Material _previousSkybox;
            readonly bool _previousFog;
            readonly List<(Light light, bool enabled)> _foreignLights = new List<(Light, bool)>();
            readonly List<UnityEngine.Object> _objects = new List<UnityEngine.Object>();
            readonly List<(AtomImpostorBatch batch, Material material, Bounds bounds)> _atoms =
                new List<(AtomImpostorBatch, Material, Bounds)>();
            readonly RenderTexture _target;
            readonly Camera _camera;
            readonly Light _key;
            readonly int _layer;

            public LightShadows KeyShadows { set => _key.shadows = value; }
            public Light Key => _key;
            public int Layer => _layer;

            /// <param name="cascades">1: one map around the camera; 4: the splits of a
            /// typical third-person asset, so the atoms straddle cascade borders.</param>
            /// <param name="softQuality">Width of the soft-shadow filter: 1 = 4 taps, 2 = 5x5,
            /// 3 = 7x7 (URP's Low, Medium, High).</param>
            /// <param name="shadowResolution">Width of the shadow map. URP's assets use 2048
            /// or 4096; a smaller one makes texels as wide, next to what is drawn, as they
            /// are for a molecule in the far cascades of a wide scene.</param>
            public ShadowTestScene(LightShadows shadows, int cascades, int softQuality = 1, int shadowResolution = 2048)
            {
                _previousPipeline = GraphicsSettings.renderPipelineAsset;
                _previousAmbientMode = RenderSettings.ambientMode;
                _previousAmbientLight = RenderSettings.ambientLight;
                _previousReflectionIntensity = RenderSettings.reflectionIntensity;
                _previousSkybox = RenderSettings.skybox;
                _previousFog = RenderSettings.fog;

                // Whatever scene the editor has open keeps its lights out of this one, and
                // every scene draws on a layer of its own: Graphics.RenderPrimitives draws
                // stay queued for the frame, so a later scene must not pick up an earlier
                // scene's atoms.
                foreach (var light in UnityEngine.Object.FindObjectsOfType<Light>())
                {
                    _foreignLights.Add((light, light.enabled));
                    light.enabled = false;
                }
                _layer = 8 + (s_scenes++ % 24);

                var rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
                var pipeline = ScriptableObject.CreateInstance<UniversalRenderPipelineAsset>();
                var so = new SerializedObject(pipeline);
                so.FindProperty("m_RendererDataList").GetArrayElementAtIndex(0).objectReferenceValue = rendererData;
                so.FindProperty("m_MainLightShadowsSupported").boolValue = true;
                so.FindProperty("m_MainLightShadowmapResolution").intValue = shadowResolution;
                so.FindProperty("m_ShadowCascadeCount").intValue = cascades;
                so.FindProperty("m_ShadowDistance").floatValue = 30f;
                so.FindProperty("m_SoftShadowsSupported").boolValue = true; // earlier 14.0.x; later ones carry m_ShadowType too
                so.FindProperty("m_ShadowType").enumValueIndex = 1;         // Soft
                so.FindProperty("m_SoftShadowQuality").intValue = softQuality;
                so.ApplyModifiedPropertiesWithoutUndo();
                _objects.Add(rendererData);
                _objects.Add(pipeline);
                GraphicsSettings.renderPipelineAsset = pipeline;

                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = Color.black;
                RenderSettings.reflectionIntensity = 0f;
                RenderSettings.skybox = null;
                RenderSettings.fog = false;

                var cameraObject = new GameObject("ShadowTestCamera") { layer = _layer };
                cameraObject.transform.position = new Vector3(0f, 0f, CameraZ);
                _camera = cameraObject.AddComponent<Camera>();
                _camera.orthographic = true;
                _camera.orthographicSize = HalfSize;
                _camera.nearClipPlane = 0.3f;
                _camera.farClipPlane = 50f;
                _camera.cullingMask = 1 << _layer;
                _camera.clearFlags = CameraClearFlags.SolidColor;
                _camera.backgroundColor = Color.black;
                _target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                _camera.targetTexture = _target;
                _objects.Add(cameraObject);

                var lightObject = new GameObject("ShadowTestKey") { layer = _layer };
                lightObject.transform.rotation = Quaternion.LookRotation(KeyDirection);
                _key = lightObject.AddComponent<Light>();
                _key.type = LightType.Directional;
                _key.color = Color.white;
                _key.intensity = 1f;
                _key.cullingMask = 1 << _layer;
                _key.shadows = shadows;
                _objects.Add(lightObject);
            }

            public void AddPlane()
            {
                var plane = GameObject.CreatePrimitive(PrimitiveType.Quad);
                plane.name = "ShadowTestPlane";
                plane.layer = _layer;
                plane.transform.localScale = new Vector3(4f * HalfSize, 4f * HalfSize, 1f);
                SetupLit(plane, Color.white, ShadowCastingMode.Off); // the ground never shades itself
            }

            public void AddBox(Vector3 center, Vector3 size)
            {
                var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
                box.name = "ShadowTestBox";
                box.layer = _layer;
                box.transform.position = center;
                box.transform.localScale = size;
                SetupLit(box, Color.white, ShadowCastingMode.On);
            }

            /// <summary>The molecular surface shader on a mesh of the test's choosing; the
            /// caller keeps the mesh. <paramref name="casting"/> is the renderer's "Cast
            /// Shadows": the shader's ShadowCaster pass runs only while it is on.</summary>
            public MeshRenderer AddSurface(Mesh mesh, string shaderName, Vector3 center, Quaternion rotation, float scale,
                                           ShadowCastingMode casting, float alpha = 1f)
            {
                var surface = new GameObject("ShadowTestSurface") { layer = _layer };
                surface.transform.SetPositionAndRotation(center, rotation);
                surface.transform.localScale = Vector3.one * scale;
                surface.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = surface.AddComponent<MeshRenderer>();
                var material = new Material(Shader.Find(shaderName));
                material.SetFloat("_Alpha", alpha);
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = casting;
                _objects.Add(surface);
                _objects.Add(material);
                return renderer;
            }

            void SetupLit(GameObject go, Color color, ShadowCastingMode casting)
            {
                UnityEngine.Object.DestroyImmediate(go.GetComponent<Collider>());
                var material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                material.SetColor("_BaseColor", color);
                material.SetFloat("_Smoothness", 0f);
                var renderer = go.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = casting;
                _objects.Add(go);
                _objects.Add(material);
            }

            public void AddAtoms(params (Vector3 center, float radius)[] atoms)
            {
                var positions = new Vector4[atoms.Length];
                var colors = new Vector4[atoms.Length];
                var bounds = new Bounds(atoms[0].center, Vector3.one * (2f * atoms[0].radius));
                for (int i = 0; i < atoms.Length; i++)
                {
                    positions[i] = new Vector4(atoms[i].center.x, atoms[i].center.y, atoms[i].center.z, atoms[i].radius);
                    colors[i] = new Vector4(1f, 1f, 1f, 1f);
                    bounds.Encapsulate(new Bounds(atoms[i].center, Vector3.one * (2f * atoms[i].radius)));
                }
                var batch = new AtomImpostorBatch();
                batch.SetData(positions, colors, bounds);
                _atoms.Add((batch, new Material(Shader.Find("MolecularViewer/AtomImpostor")), bounds));
            }

            /// <summary>World point on the plane z = 0 under the centre of image pixel (x, y).
            /// Row 0 of the readback is the bottom of the image.</summary>
            public static Vector3 PlanePoint(int x, int y)
                => new Vector3(-HalfSize + (x + 0.5f) * Pixel, -HalfSize + (y + 0.5f) * Pixel, 0f);

            public static void ForEachPixel(Action<int, int, Vector3> visit)
            {
                for (int y = 0; y < Height; y++)
                    for (int x = 0; x < Width; x++)
                        visit(x, y, PlanePoint(x, y));
            }

            /// <summary>Whether the XY footprint of a sphere centred at <paramref name="center"/>
            /// covers <paramref name="q"/> — what the test camera, looking down +Z, draws there.</summary>
            public static bool OverlapsSphere(Vector3 q, Vector3 center, float radius)
                => (new Vector2(q.x - center.x, q.y - center.y)).sqrMagnitude < radius * radius;

            /// <summary>How far the light ray through <paramref name="from"/> passes from the
            /// sphere's centre: below its radius, the sphere shadows the point. Infinite when
            /// the sphere lies down the light from it, behind its back.</summary>
            public static float RayClearance(Vector3 from, Vector3 center, Vector3 lightDirection)
            {
                Vector3 v = from - center; // from the sphere down the light when the sphere is in front
                float along = Vector3.Dot(v, lightDirection);
                return along < 0f ? float.MaxValue : (v - along * lightDirection).magnitude;
            }

            /// <summary>Whether an axis-aligned box stands between <paramref name="from"/> and
            /// the light, i.e. the up-the-light ray from it enters the box.</summary>
            public static bool BlockedByBox(Vector3 from, Vector3 lightDirection, Vector3 center, Vector3 size)
            {
                var min = center - size * 0.5f;
                var max = center + size * 0.5f;
                Vector3 dir = -lightDirection; // towards the light
                float tMin = 0f, tMax = float.MaxValue;
                for (int axis = 0; axis < 3; axis++)
                {
                    if (Mathf.Abs(dir[axis]) < 1e-6f)
                    {
                        if (from[axis] < min[axis] || from[axis] > max[axis]) return false;
                        continue;
                    }
                    float t1 = (min[axis] - from[axis]) / dir[axis];
                    float t2 = (max[axis] - from[axis]) / dir[axis];
                    tMin = Mathf.Max(tMin, Mathf.Min(t1, t2));
                    tMax = Mathf.Min(tMax, Mathf.Max(t1, t2));
                }
                return tMax > tMin && tMax > 0f;
            }

            /// <summary>The front surface point of a sphere of radius <paramref name="radius"/>
            /// centred at <paramref name="center"/> under image pixel (x, y), as the test camera
            /// (orthographic, looking down +Z) sees it; false where the pixel misses it.</summary>
            public static bool SphereSurface(int x, int y, Vector3 center, float radius, out Vector3 p, out Vector3 n)
            {
                // orthographic camera looking down +Z: the column at the pixel's (x, y)
                var q = PlanePoint(x, y);
                p = Vector3.zero; n = Vector3.zero;
                float dx = q.x - center.x, dy = q.y - center.y;
                float depth = radius * radius - dx * dx - dy * dy;
                if (depth <= 0f) return false;
                p = new Vector3(q.x, q.y, center.z - Mathf.Sqrt(depth));
                n = (p - center) / radius;
                return true;
            }

            public Color[] Render()
            {
                foreach (var (batch, material, bounds) in _atoms)
                    batch.Render(material, Matrix4x4.identity, bounds, 1f, castShadows: true, _layer);
                _camera.Render();

                var previous = RenderTexture.active;
                RenderTexture.active = _target;
                var readback = new Texture2D(Width, Height, TextureFormat.RGBAFloat, false, true);
                Color[] pixels;
                try
                {
                    readback.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                    readback.Apply();
                    pixels = readback.GetPixels();
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(readback);
                    RenderTexture.active = previous;
                }
                return pixels;
            }

            public void Dispose()
            {
                foreach (var (batch, _, _) in _atoms) batch.Dispose();
                for (int i = _objects.Count - 1; i >= 0; i--)
                    if (_objects[i] != null) UnityEngine.Object.DestroyImmediate(_objects[i]);
                _target.Release();
                UnityEngine.Object.DestroyImmediate(_target);

                foreach (var (light, enabled) in _foreignLights)
                    if (light != null) light.enabled = enabled;
                GraphicsSettings.renderPipelineAsset = _previousPipeline;
                RenderSettings.ambientMode = _previousAmbientMode;
                RenderSettings.ambientLight = _previousAmbientLight;
                RenderSettings.reflectionIntensity = _previousReflectionIntensity;
                RenderSettings.skybox = _previousSkybox;
                RenderSettings.fog = _previousFog;
            }
        }
}

// Molecular Viewer — GPU check of the impostor quad sizing (AtomImpostorQuad.hlsl).
//
// A compute kernel evaluates the very function the atom shaders call. The reference is
// a brute-force bounding box of the same region, found by walking the boundaries of
// "rays that hit the sphere in front of the camera" ∩ "visible region of the quad
// plane" — an independent route to the truth, so the closed form is checked both
// ways: the quad must hold the whole silhouette (too small = the flat-cut bug) and
// must not be bigger than the silhouette (too big = overdraw: every extra pixel is
// discarded one step later, which is what a camera inside a molecule pays for every
// atom beside or behind it).

using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace MolecularViewer.Tests
{
    public class ImpostorQuadBoundsTests
    {
        const float Radius = 1f;
        const string ProbePath = "Packages/com.cybermaestro.moleculeviewer/Tests/Editor/ImpostorQuadProbe.compute";
        const int ArcSamples = 4096, EdgeSamples = 512, SliverGrid = 64;
        const float NearPlaneMargin = 1.05f; // the vertex stage puts the quad no nearer than this

        [Test]
        public void QuadIsTheBoundingBoxOfTheVisibleSilhouette()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || !SystemInfo.supportsComputeShaders)
                Assert.Ignore("no compute-capable graphics device — the kernel cannot run here");
            var probe = AssetDatabase.LoadAssetAtPath<ComputeShader>(ProbePath);
            Assert.IsNotNull(probe, "ImpostorQuadProbe.compute not found — was the package renamed?");

            var cases = StructuredCases();
            AddRandomCases(cases, cases.Count + 200, new System.Random(20261126));

            // three float4 per case: center + radius, then depth + reach, then padding
            var configs = new Vector4[cases.Count * 3];
            for (int i = 0; i < cases.Count; i++)
            {
                var (_, center, near) = cases[i];
                Matrix4x4 proj = ImpostorReference.Projection(near);
                float depth = QuadDepth(center, near);
                configs[i * 3] = new Vector4(center.x, center.y, center.z, Radius);
                configs[i * 3 + 1] = new Vector4(depth, depth / proj.m00, depth / proj.m11, 0f);
            }
            Vector4[] corners = EvaluateCorners(probe, configs);

            var failures = new List<string>();
            for (int i = 0; i < cases.Count; i++)
            {
                string failure = CheckCase(cases[i], corners[i * 2], corners[i * 2 + 1]);
                if (failure != null) failures.Add(failure);
            }
            Assert.IsEmpty(failures, string.Join("\n", failures));
        }

        /// <summary>Null when the quad the kernel built for this case matches the reference.</summary>
        static string CheckCase((string name, Vector3 center, float near) c, Vector4 lowCorners, Vector4 highCorners)
        {
            Matrix4x4 proj = ImpostorReference.Projection(c.near);
            float depth = QuadDepth(c.center, c.near);
            var reach = new Vector2(depth / proj.m00, depth / proj.m11);
            bool empty = !VisibleBounds(c.center, depth, reach, out Vector2 min, out Vector2 max);

            // corner (-1,-1) carries lo, corner (1,1) carries hi
            var lo = new Vector2(lowCorners.x, lowCorners.y);
            var hi = new Vector2(lowCorners.z, highCorners.w);
            var problems = EmptinessProblems(empty, reach, min, max, lo, hi, out bool comparable);
            if (comparable)
            {
                float d = -c.center.z;
                problems.AddRange(AxisProblems('x', d, c.center.x, reach.x, new Vector2(min.x, max.x), new Vector2(lo.x, hi.x),
                                               CutAcross(min.y, max.y, reach.y)));
                problems.AddRange(AxisProblems('y', d, c.center.y, reach.y, new Vector2(min.y, max.y), new Vector2(lo.y, hi.y),
                                               CutAcross(min.x, max.x, reach.x)));
            }
            return problems.Count == 0
                ? null
                : $"{c.name} {c.center.ToString("F3")} near={c.near:F2}: {string.Join("; ", problems)}";
        }

        /// <summary>Whether the silhouette runs past an edge of the visible region along
        /// <paramref name="axis"/>: then its extent along the other axis is only bounded
        /// by the quad, not matched.</summary>
        static bool CutAcross(float minAxis, float maxAxis, float reachAxis)
            => minAxis <= -reachAxis + 5e-4f * reachAxis || maxAxis >= reachAxis - 5e-4f * reachAxis;

        /// <summary>Depth of the quad plane — the vertex stage's rule: the center's own
        /// depth, but never nearer than the near clip plane.</summary>
        static float QuadDepth(Vector3 center, float near) => Mathf.Max(-center.z, near * NearPlaneMargin);

        /// <summary>Where quad and reference disagree on whether anything is visible.
        /// <paramref name="comparable"/> is false once that is settled (one draw call
        /// cannot be both empty and non-empty).</summary>
        static List<string> EmptinessProblems(bool empty, Vector2 reach, Vector2 min, Vector2 max, Vector2 lo, Vector2 hi,
                                              out bool comparable)
        {
            var problems = new List<string>();
            string spans = $"[{min.x:F4}..{max.x:F4}] x [{min.y:F4}..{max.y:F4}]";
            string quad = $"[{lo.x:F4}..{hi.x:F4}] x [{lo.y:F4}..{hi.y:F4}]";
            bool quadEmpty = lo.x >= hi.x || lo.y >= hi.y;
            if (empty && !quadEmpty)
            {
                // The box of the two axis projections can stay non-empty while the region
                // itself misses the screen — a thin wedge passing outside a corner. A few
                // pixels of that are the price of the closed form; real area is not.
                float pixels = Mathf.Max(hi.x - lo.x, 0f) * Mathf.Max(hi.y - lo.y, 0f)
                               / (4f * reach.x * reach.y) * (ImpostorReference.Width * ImpostorReference.Height);
                if (pixels > 16f)
                    problems.Add($"nothing of the sphere is visible, but the quad covers {pixels:F0} px {quad}");
            }
            else if (!empty && quadEmpty)
                problems.Add($"the visible silhouette {spans} got an empty quad");
            comparable = !empty && !quadEmpty;
            return problems;
        }

        /// <summary>What is wrong with the quad's span along one screen axis: d = the
        /// center's depth, a = its coordinate along the axis. The span is exact for the
        /// whole silhouette; it is only required to cover, not to match, when the quad is
        /// deliberately the visible region (the camera is within the sphere's reach across
        /// the axis, or the sphere is tangent to the camera plane) or when the silhouette
        /// is cut by a screen edge across the axis.</summary>
        static List<string> AxisProblems(char axis, float d, float a, float reachAxis, Vector2 silhouette, Vector2 quad,
                                         bool cutAcross)
        {
            var problems = new List<string>();
            float tol = 5e-4f * reachAxis;
            string span = $"[{silhouette.x:F5}..{silhouette.y:F5}]";
            string quadSpan = $"[{quad.x:F5}..{quad.y:F5}]";
            if (quad.x > silhouette.x + tol) problems.Add($"{axis}: quad starts at {quad.x:F5}, the silhouette at {silhouette.x:F5} — cut off");
            if (quad.y < silhouette.y - tol) problems.Add($"{axis}: quad ends at {quad.y:F5}, the silhouette at {silhouette.y:F5} — cut off");
            if (quad.x < -reachAxis - tol || quad.y > reachAxis + tol)
                problems.Add($"{axis}: quad {quadSpan} leaves the visible region ±{reachAxis:F5} (silhouette {span})");

            float d2 = d * d, r2 = Radius * Radius;
            bool singular = Mathf.Abs(d2 - r2) <= 1e-4f * (d2 + r2);
            float k = d2 + a * a - r2;
            if (singular || cutAcross || k <= 1e-5f * (d2 + a * a + r2)) return problems;

            if (Mathf.Abs(quad.x - silhouette.x) > tol)
                problems.Add($"{axis}: quad starts at {quad.x:F5} but the silhouette only at {silhouette.x:F5} — overdraw");
            if (Mathf.Abs(quad.y - silhouette.y) > tol)
                problems.Add($"{axis}: quad ends at {quad.y:F5} but the silhouette only at {silhouette.y:F5} — overdraw");
            return problems;
        }

        /// <summary>Quad corners as the kernel computed them: per case two float4 —
        /// (lo.x, lo.y, hi.x, lo.y) then (lo.x, hi.y, hi.x, hi.y).</summary>
        static Vector4[] EvaluateCorners(ComputeShader probe, Vector4[] configs)
        {
            int kernel = probe.FindKernel("QuadCorners");
            var corners = new Vector4[configs.Length / 3 * 2];
            using (var input = new ComputeBuffer(configs.Length, 16))
            using (var output = new ComputeBuffer(corners.Length, 16))
            {
                input.SetData(configs);
                probe.SetBuffer(kernel, "_Configs", input);
                probe.SetBuffer(kernel, "_Corners", output);
                probe.Dispatch(kernel, Mathf.CeilToInt(configs.Length / 3f / 64f), 1, 1);
                output.GetData(corners); // blocks until the kernel is done
            }
            return corners;
        }

        /// <summary>Brute-force bounding box, on the quad plane z = -depth, of the plane's
        /// visible points whose ray from the view-space origin hits the sphere in front of
        /// the camera. Returns false when no visible point hits.</summary>
        static bool VisibleBounds(Vector3 c, float depth, Vector2 reach, out Vector2 min, out Vector2 max)
        {
            min = Vector2.zero;
            max = Vector2.zero;
            var box = new SilhouetteBox(c, depth, reach);
            if (!box.CameraOutside) return false; // inside the sphere: every hit is behind the camera
            // the rim already lies on the region's border, so it only has to be inside the
            // visible region; the edges are inside the region wherever the ray hits
            box.Walk(t => box.Rim(2f * Mathf.PI * t), box.InView, ArcSamples);
            for (int edge = 0; edge < 4; edge++) box.Walk(t => box.EdgePoint(edge, t), box.Hits, EdgeSamples);
            if (!box.Any && !box.ProbeInterior()) return false;
            min = box.Min;
            max = box.Max;
            return true;
        }

        /// <summary>Extremes of the convex "ray hits the sphere in front of the camera"
        /// region of the quad plane, read off its boundaries: a spherical cap inside the
        /// forward hemisphere projects gnomonically to a convex region, so every extreme
        /// sits either on the cap's rim or on the visible region's own edges.</summary>
        sealed class SilhouetteBox
        {
            readonly Vector3 e;       // direction to the sphere's center
            readonly float sin, cos;  // of the silhouette's angular radius
            readonly Vector3 f, g;    // basis perpendicular to e
            readonly float depth;
            readonly Vector2 reach;

            public Vector2 Min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            public Vector2 Max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            public bool Any { get; private set; }
            public bool CameraOutside { get; }

            public SilhouetteBox(Vector3 c, float depth, Vector2 reach)
            {
                float dist = c.magnitude;
                CameraOutside = dist > Radius;
                e = c / dist;
                sin = Radius / dist;
                cos = Mathf.Sqrt(Mathf.Max(0f, 1f - sin * sin));
                f = Vector3.Cross(e, Mathf.Abs(e.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                g = Vector3.Cross(e, f);
                this.depth = depth;
                this.reach = reach;
            }

            /// <summary>Where the tangent ray at angle phi (around the center direction)
            /// meets the plane; off the plane when the ray points behind the camera or
            /// alongside it.</summary>
            public Vector2 Rim(float phi)
            {
                Vector3 u = cos * e + sin * (Mathf.Cos(phi) * f + Mathf.Sin(phi) * g);
                float scale = u.z < -1e-6f ? depth / -u.z : float.PositiveInfinity;
                return new Vector2(u.x * scale, u.y * scale);
            }

            public Vector2 EdgePoint(int edge, float t)
            {
                var a = new Vector2(-reach.x, -reach.y);
                var b = new Vector2(reach.x, -reach.y);
                var c = new Vector2(reach.x, reach.y);
                var d = new Vector2(-reach.x, reach.y);
                switch (edge & 3)
                {
                    case 0: return Vector2.Lerp(a, b, t);
                    case 1: return Vector2.Lerp(b, c, t);
                    case 2: return Vector2.Lerp(c, d, t);
                    default: return Vector2.Lerp(d, a, t);
                }
            }

            public bool InView(Vector2 p) => Mathf.Abs(p.x) <= reach.x && Mathf.Abs(p.y) <= reach.y;

            public bool Hits(Vector2 p)
            {
                var q = new Vector3(p.x, p.y, -depth);
                return Vector3.Dot(q, e) >= cos * q.magnitude;
            }

            /// <summary>Adds the stretch of the curve on which the predicate holds: sampled,
            /// with both ends of every stretch pinned down by bisection.</summary>
            public void Walk(System.Func<float, Vector2> curve, System.Func<Vector2, bool> inside, int samples)
            {
                bool prev = false;
                for (int i = 0; i <= samples; i++)
                {
                    float t = (float)i / samples;
                    bool now = inside(curve(t));
                    if (now) Include(curve(t));
                    if (i > 0 && now != prev)
                        Include(curve(Bisect(m => inside(curve(m)), prev, (float)(i - 1) / samples, t)));
                    prev = now;
                }
            }

            /// <summary>No boundary crossed the visible region: either the region lies
            /// entirely inside the silhouette, or it holds nothing but a sliver thinner
            /// than the walks above can see.</summary>
            public bool ProbeInterior()
            {
                if (Hits(Vector2.zero))
                {
                    Include(-reach);
                    Include(reach);
                    return true;
                }
                for (int y = 0; y < SliverGrid; y++)
                    for (int x = 0; x < SliverGrid; x++)
                    {
                        var p = new Vector2(Mathf.Lerp(-reach.x, reach.x, (x + 0.5f) / SliverGrid),
                                            Mathf.Lerp(-reach.y, reach.y, (y + 0.5f) / SliverGrid));
                        if (Hits(p)) Include(p);
                    }
                return Any;
            }

            void Include(Vector2 p)
            {
                Any = true;
                Min = Vector2.Min(Min, p);
                Max = Vector2.Max(Max, p);
            }
        }

        /// <summary>The t in [a, b] where the predicate flips (it holds at a iff
        /// <paramref name="holdsAtA"/>), by bisection.</summary>
        static float Bisect(System.Func<float, bool> predicate, bool holdsAtA, float a, float b)
        {
            for (int step = 0; step < 40; step++)
            {
                float m = 0.5f * (a + b);
                if (predicate(m) == holdsAtA) a = m;
                else b = m;
            }
            return 0.5f * (a + b);
        }

        static List<(string name, Vector3 center, float near)> StructuredCases()
        {
            float r = Radius;
            return new List<(string, Vector3, float)>
            {
                ("far_on_axis", new Vector3(0f, 0f, -50f * r), 0.1f),
                ("eight_radii_on_axis", new Vector3(0f, 0f, -8f * r), 0.1f),
                ("two_radii_on_axis", new Vector3(0f, 0f, -2f * r), 0.1f),
                ("off_axis_lower_right", new Vector3(1.4f * r, -0.9f * r, -2.6f * r), 0.1f),
                ("off_axis_upper_left", new Vector3(-1.2f * r, 0.7f * r, -2.4f * r), 0.1f),
                ("center_nearer_than_near_plane", new Vector3(0.6f * r, 0f, -1.5f * r), 2f * r),
                ("straddling_the_camera_plane", new Vector3(1.2f * r, 0f, -0.5f * r), 0.1f),
                ("center_just_off_the_screen", new Vector3(3.2f * r, 0f, -2.6f * r), 0.1f),
                ("above_the_camera", new Vector3(0f, 5f * r, -0.5f * r), 0.1f),
                ("beside_the_camera", new Vector3(5f * r, 0f, -0.05f * r), 0.1f),
                ("beside_and_behind", new Vector3(3f * r, 0f, 0.2f * r), 0.1f),
                ("behind_the_camera", new Vector3(0f, 0f, 3f * r), 0.1f),
                ("camera_inside_sphere", new Vector3(0.3f * r, 0.2f * r, -0.5f * r), 0.1f),
                ("tangent_to_the_camera_plane", new Vector3(0.3f * r, 0f, -1f * r), 0.1f),
            };
        }

        /// <summary>Spheres anywhere around the camera — in front, beside, behind, inside
        /// it — with near planes from well within the radius to beyond the center. The
        /// tangent-to-camera-plane singularity is kept out: there the quad is deliberately
        /// the whole visible region (the structured case above covers it).</summary>
        static void AddRandomCases(List<(string name, Vector3 center, float near)> cases, int total, System.Random rng)
        {
            float Range(float lo, float hi) => (float)(lo + (hi - lo) * rng.NextDouble());
            while (cases.Count < total)
            {
                var center = new Vector3(Range(-8f, 8f), Range(-8f, 8f), -Range(-1.6f, 14f)) * Radius;
                float d = -center.z;
                if (Mathf.Abs(d * d - Radius * Radius) <= 1e-2f * (d * d + Radius * Radius)) continue;
                cases.Add(($"random_{cases.Count}", center, Range(0.05f, 3f)));
            }
        }
    }
}

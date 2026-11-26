// Molecular Viewer — source-level contract for the package shaders. The rules
// checked here are about how the source is written, so they are asserted on the
// source text (what the shaders actually draw is covered on the GPU by
// ImpostorSilhouetteTests).

using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace MolecularViewer.Tests
{
    public class ShaderSourceTests
    {
        const string ShaderDir = "Packages/com.cybermaestro.moleculeviewer/Runtime/Shaders";

        /// <summary>The 4x4 per-draw matrices. Their mul() partners must be explicit float4s.</summary>
        static readonly string[] Matrix4x4Operands =
        {
            "GetObjectToWorldMatrix()", "GetWorldToObjectMatrix()", "_ObjectToWorld",
            "UNITY_MATRIX_M", "UNITY_MATRIX_I_M", "UNITY_MATRIX_V", "UNITY_MATRIX_I_V",
            "UNITY_MATRIX_P", "UNITY_MATRIX_I_P", "UNITY_MATRIX_VP", "UNITY_MATRIX_I_VP",
            "UNITY_MATRIX_MV", "UNITY_MATRIX_MVP",
        };

        [Test]
        public void Matrix4x4MulsTakeAnExplicitHomogeneousCoordinate()
        {
            // regression: SurfaceVert passed a bare float3 to GetObjectToWorldMatrix(). The
            // compiler's vector promotion made w = 0, so the object's translation was dropped
            // and the surface rendered at the world origin as soon as its viewer moved off it
            // (the selection outline, drawn with Unity's replacement material, stayed correct).
            string dir = Path.Combine(Directory.GetParent(Application.dataPath).FullName, ShaderDir);
            var files = Directory.GetFiles(dir)
                .Where(f => f.EndsWith(".shader") || f.EndsWith(".hlsl"))
                .OrderBy(f => f)
                .ToList();
            Assert.IsNotEmpty(files, "package shaders not found — did the package path change?");

            var offenders = new List<string>();
            foreach (var file in files)
            {
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                    foreach (var args in MulArgs(lines[i]))
                    {
                        if (args.Count != 2 || !Matrix4x4Operands.Contains(args[0])) continue;
                        if (args[1].StartsWith("float4(")) continue;
                        offenders.Add($"{Path.GetFileName(file)}:{i + 1}: mul({args[0]}, {args[1]})");
                    }
            }
            Assert.IsEmpty(offenders, "4x4 matrix mul without an explicit homogeneous coordinate:\n"
                                     + string.Join("\n", offenders));
        }

        /// <summary>Trimmed top-level arguments of every mul(...) call on one source line.</summary>
        static IEnumerable<List<string>> MulArgs(string line)
        {
            int at = 0;
            while ((at = line.IndexOf("mul(", at, System.StringComparison.Ordinal)) >= 0)
            {
                bool isCall = at == 0 || !(char.IsLetterOrDigit(line[at - 1]) || line[at - 1] == '_');
                int open = at + 3;
                at = open + 1; // resume the search past the parenthesis
                if (!isCall) continue;

                var args = new List<string>();
                int depth = 1;
                int start = open + 1;
                for (int i = start; i < line.Length; i++)
                {
                    char c = line[i];
                    if (c == '(') depth++;
                    else if (c == ')')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            args.Add(line.Substring(start, i - start));
                            break;
                        }
                    }
                    else if (c == ',' && depth == 1)
                    {
                        args.Add(line.Substring(start, i - start));
                        start = i + 1;
                    }
                }
                yield return args.Select(a => a.Trim()).ToList();
            }
        }
    }
}

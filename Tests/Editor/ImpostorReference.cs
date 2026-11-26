// Molecular Viewer — CPU reference shared by the atom impostor GPU tests: the
// fragment stage's own ray/sphere test, evaluated at pixel centres.

using UnityEngine;

namespace MolecularViewer.Tests
{
    internal static class ImpostorReference
    {
        public const int Width = 320, Height = 240;
        public const float Fov = 75f; // wide enough that a sphere two radii away still fits on screen
        public const float Far = 100f;

        /// <summary>Projection of the test camera in the unflipped convention that the
        /// reference rays use (<see cref="GL.GetGPUProjectionMatrix"/> takes it to the GPU).</summary>
        public static Matrix4x4 Projection(float near)
            => Matrix4x4.Perspective(Fov, (float)Width / Height, near, Far);

        /// <summary>The fragment stage's own test at every pixel centre — clip(disc), then
        /// clip(t) on the near root — for a camera at the view-space origin. Row 0 is the
        /// bottom of the image, like <see cref="Texture2D.GetPixels32"/>.</summary>
        public static bool[] HitMask(Vector3 centerVS, float radius, Matrix4x4 proj)
        {
            var mask = new bool[Width * Height];
            for (int y = 0; y < Height; y++)
            {
                float dirY = ((y + 0.5f) / Height * 2f - 1f) / proj.m11;
                for (int x = 0; x < Width; x++)
                {
                    float dirX = ((x + 0.5f) / Width * 2f - 1f) / proj.m00;
                    var dir = new Vector3(dirX, dirY, -1f).normalized;
                    float b = Vector3.Dot(dir, centerVS);
                    float disc = b * b - (centerVS.sqrMagnitude - radius * radius);
                    mask[y * Width + x] = disc >= 0f && b > 0f && b * b > disc;
                }
            }
            return mask;
        }
    }
}

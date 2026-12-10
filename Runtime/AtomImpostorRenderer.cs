// Molecular Viewer — per-subunit procedural atom batch (one RenderPrimitives call).

using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace MolecularViewer
{
    /// <summary>Atom buffers for one subunit, drawn in a single
    /// <see cref="Graphics.RenderPrimitives"/> call. Positions are molecule-local;
    /// the per-subunit transform is passed per draw (MaterialPropertyBlock) so
    /// animated subunit GameObjects move their atoms. Buffers are owned by the
    /// caller's material pair (opaque + transparent variants share this batch's
    /// data through the property block).</summary>
    public class AtomImpostorBatch : IDisposable
    {
        GraphicsBuffer _posRadius;
        GraphicsBuffer _colors;
        int _atomCount;
        Bounds _localBounds;
        readonly MaterialPropertyBlock _mpb = new MaterialPropertyBlock(); // reused per draw

        public int AtomCount => _atomCount;
        public bool HasData => _posRadius != null && _atomCount > 0;

        /// <summary>Upload atom data (molecule-local positions/radii in scene units).</summary>
        public void SetData(Vector4[] posRadius, Vector4[] colors, Bounds localBounds)
        {
            DisposeBuffers();
            _atomCount = posRadius.Length;
            _localBounds = localBounds;
            if (_atomCount == 0) return;

            _posRadius = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _atomCount, 16);
            _posRadius.SetData(posRadius);
            _colors = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _atomCount, 16);
            _colors.SetData(colors);
        }

        /// <summary>Re-upload only the color buffer (recolor without geometry rebuild).</summary>
        public void SetColors(Vector4[] colors)
        {
            if (_colors == null || colors.Length != _atomCount) return;
            _colors.SetData(colors);
        }

        /// <summary>Replace positions (trajectory frame). Radii/colors stay; the local
        /// bounds should track the new extent for frustum culling.</summary>
        public void SetPositions(Vector4[] posRadius, Bounds localBounds)
        {
            if (_posRadius == null || posRadius.Length != _atomCount) return;
            _posRadius.SetData(posRadius);
            _localBounds = localBounds;
        }

        /// <summary>Submit one draw. <paramref name="material"/> selects the opaque or
        /// transparent impostor variant; buffers and the subunit transform travel in the
        /// property block. <paramref name="radiusScale"/> scales every atom's radius
        /// with the subunit's GameObject scale — radii live in the vertex data, outside
        /// the matrix (<see cref="MoleculeRenderer.AtomRadiusScale(Vector3)"/>).
        /// <paramref name="castShadows"/> lets the same batch render into the shadow maps
        /// of the lights that cast (the opaque shader's ShadowCaster pass); the batch's
        /// world bounds cull it per cascade, and the light-facing quad, the ray-cast depth
        /// and the bias all come from the shader. Shadows are read either way — that is
        /// a keyword the scene's lights turn on, not a per-draw flag.
        /// <paramref name="layer"/> is the layer the atoms count as, for camera culling
        /// masks and light culling masks — the default is the Default layer.</summary>
        public void Render(Material material, Matrix4x4 objectToWorld, Bounds worldBounds, float radiusScale, bool castShadows = false, int layer = 0)
        {
            if (material == null || !HasData) return;
            _mpb.SetBuffer("_AtomPosRadius", _posRadius);
            _mpb.SetBuffer("_AtomColor", _colors);
            _mpb.SetMatrix("_ObjectToWorld", objectToWorld);
            _mpb.SetFloat("_RadiusScale", radiusScale);
            var rp = new RenderParams(material)
            {
                worldBounds = worldBounds,
                matProps = _mpb,
                layer = layer,
                shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                receiveShadows = true
            };
            // 6 vertices per atom: the impostor quad is expanded as 2 non-shared-edge
            // triangles (kCorners[6]); submitting only *2 leaves 2/3 of the atoms
            // without geometry — the "spacefill shows only part of the chain" bug
            Graphics.RenderPrimitives(rp, MeshTopology.Triangles, _atomCount * 6);
        }

        void DisposeBuffers()
        {
            _posRadius?.Dispose();
            _colors?.Dispose();
            _posRadius = null;
            _colors = null;
        }

        public void Dispose() => DisposeBuffers();
    }
}

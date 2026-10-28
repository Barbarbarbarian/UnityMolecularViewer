// Molecular Viewer — procedural atom impostor renderer (1 draw call for all atoms).

using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace MolecularViewer
{
    /// <summary>Renders every atom as a ray-cast sphere impostor in a single
    /// <see cref="Graphics.RenderPrimitives"/> call. Call <see cref="Render"/> once per
    /// frame (LateUpdate). Materials are owned by the caller (opaque + transparent
    /// variants of the same impostor core); buffers are bound on both at setup.</summary>
    public class AtomImpostorRenderer : IDisposable
    {
        GraphicsBuffer _posRadius;
        GraphicsBuffer _colors;
        Material _opaque;
        Material _transparent;
        int _atomCount;
        Bounds _worldBounds;
        bool _useTransparent;

        public bool IsValid => _posRadius != null && (_opaque != null || _transparent != null);

        /// <summary>Render with the transparent variant (Queue=Transparent, ZWrite Off).</summary>
        public bool Transparent
        {
            get => _useTransparent;
            set => _useTransparent = value;
        }

        public void SetMaterials(Material opaque, Material transparent)
        {
            _opaque = opaque;
            _transparent = transparent;
        }

        /// <summary>Upload atom data. Positions/radii in scene units; bounds for frustum culling.</summary>
        public void SetData(Vector4[] posRadius, Vector4[] colors, Bounds worldBounds)
        {
            DisposeBuffers();
            _atomCount = posRadius.Length;
            _worldBounds = worldBounds;
            if (_atomCount == 0) return;

            _posRadius = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _atomCount, 16);
            _posRadius.SetData(posRadius);
            _colors = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _atomCount, 16);
            _colors.SetData(colors);
            BindBuffers();
        }

        /// <summary>Re-upload only the color buffer (recolor / alpha change without geometry rebuild).</summary>
        public void SetColors(Vector4[] colors)
        {
            if (_colors == null || colors.Length != _atomCount) return;
            _colors.SetData(colors);
        }

        void BindBuffers()
        {
            _opaque?.SetBuffer("_AtomPosRadius", _posRadius);
            _opaque?.SetBuffer("_AtomColor", _colors);
            _transparent?.SetBuffer("_AtomPosRadius", _posRadius);
            _transparent?.SetBuffer("_AtomColor", _colors);
        }

        public void Render()
        {
            if (!IsValid || _atomCount == 0) return;
            var material = _useTransparent ? (_transparent ?? _opaque) : (_opaque ?? _transparent);
            var rp = new RenderParams(material)
            {
                worldBounds = _worldBounds,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false
            };
            Graphics.RenderPrimitives(rp, MeshTopology.Triangles, _atomCount * 2);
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

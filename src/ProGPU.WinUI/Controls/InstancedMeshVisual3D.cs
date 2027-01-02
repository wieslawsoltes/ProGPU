using System;
using System.Collections.Generic;
using System.Numerics;
using ProGPU.Scene.Cad3D;

namespace Microsoft.UI.Xaml.Media.Media3D
{
    /// <summary>
    /// Describes one GPU-instanced occurrence of a shared <see cref="MeshGeometry3D"/>
    /// with per-instance transform, optional bindless material override, tint, selection
    /// highlight, clipping-plane mask, and scientific scalar range.
    /// </summary>
    public sealed class MeshInstance3D
    {
        public Matrix4x4 Transform { get; set; } = Matrix4x4.Identity;
        public Material? Material { get; set; }
        public Vector4 TintColor { get; set; } = Vector4.One;
        public Vector4 HighlightColor { get; set; } = new(0.18f, 0.72f, 1.0f, 1.0f);
        public float HighlightIntensity { get; set; } = 1.0f;
        public CadInstanceFlags Flags { get; set; } = CadInstanceFlags.Visible;
        public uint ObjectId { get; set; }
        public uint ClipPlaneMask { get; set; } = 0xFFu;
        public float ScalarMin { get; set; } = 0.0f;
        public float ScalarMax { get; set; } = 1.0f;

        public bool IsSelected
        {
            get => (Flags & CadInstanceFlags.Selected) != 0;
            set => Flags = value ? (Flags | CadInstanceFlags.Selected) : (Flags & ~CadInstanceFlags.Selected);
        }

        public bool IsHovered
        {
            get => (Flags & CadInstanceFlags.Hovered) != 0;
            set => Flags = value ? (Flags | CadInstanceFlags.Hovered) : (Flags & ~CadInstanceFlags.Hovered);
        }

        public bool IsOccluder
        {
            get => (Flags & CadInstanceFlags.Occluder) != 0;
            set => Flags = value ? (Flags | CadInstanceFlags.Occluder) : (Flags & ~CadInstanceFlags.Occluder);
        }

        public bool IsClipExempt
        {
            get => (Flags & CadInstanceFlags.ClipExempt) != 0;
            set => Flags = value ? (Flags | CadInstanceFlags.ClipExempt) : (Flags & ~CadInstanceFlags.ClipExempt);
        }
    }

    /// <summary>
    /// High-density GPU-instanced 3D visual that renders thousands of CAD assembly parts,
    /// fasteners, or scientific glyphs from a single mega-buffer mesh batch using GPU
    /// compute frustum/occlusion culling and indirect draws.
    /// </summary>
    public class InstancedMeshVisual3D : Visual3D
    {
        public string Name { get; set; } = string.Empty;
        public MeshGeometry3D? Geometry { get; set; }
        public Material? DefaultMaterial { get; set; }
        public Matrix4x4 Transform { get; set; } = Matrix4x4.Identity;
        public bool CastSectionCap { get; set; } = true;
        public List<MeshInstance3D> Instances { get; } = new();
        public List<Visual3D> Children { get; } = new();

        /// <summary>
        /// Populates a 3D lattice of instances centered around <paramref name="origin"/>.
        /// Useful for stress-testing GPU indirect instancing and frustum/Hi-Z culling.
        /// </summary>
        public void AddGrid(
            int countX,
            int countY,
            int countZ,
            Vector3 spacing,
            Vector3? origin = null,
            Vector3? instanceScale = null,
            Func<int, int, int, Material?>? materialSelector = null,
            Func<int, int, int, Vector4>? tintSelector = null,
            uint baseObjectId = 1)
        {
            Vector3 centerOffset = origin ?? Vector3.Zero;
            Vector3 scale = instanceScale ?? Vector3.One;
            Matrix4x4 scaleM = Matrix4x4.CreateScale(scale);
            uint id = baseObjectId;

            float halfX = (countX - 1) * 0.5f;
            float halfY = (countY - 1) * 0.5f;
            float halfZ = (countZ - 1) * 0.5f;

            for (int z = 0; z < countZ; z++)
            {
                for (int y = 0; y < countY; y++)
                {
                    for (int x = 0; x < countX; x++)
                    {
                        Vector3 pos = centerOffset + new Vector3(
                            (x - halfX) * spacing.X,
                            (y - halfY) * spacing.Y,
                            (z - halfZ) * spacing.Z);

                        Instances.Add(new MeshInstance3D
                        {
                            Transform = scaleM * Matrix4x4.CreateTranslation(pos),
                            Material = materialSelector?.Invoke(x, y, z),
                            TintColor = tintSelector?.Invoke(x, y, z) ?? Vector4.One,
                            ObjectId = id++,
                        });
                    }
                }
            }
        }

        /// <summary>
        /// Populates a circular CAD bolt/fastener pattern around the Y axis.
        /// </summary>
        public void AddBoltCircle(
            int count,
            float radius,
            float yOffset = 0.0f,
            Vector3? instanceScale = null,
            Material? material = null,
            uint baseObjectId = 1000)
        {
            if (count <= 0)
            {
                return;
            }

            Vector3 scale = instanceScale ?? Vector3.One;
            Matrix4x4 scaleM = Matrix4x4.CreateScale(scale);
            for (int i = 0; i < count; i++)
            {
                float angle = (2.0f * MathF.PI * i) / count;
                float x = MathF.Cos(angle) * radius;
                float z = MathF.Sin(angle) * radius;
                Matrix4x4 rot = Matrix4x4.CreateRotationY(-angle);
                Matrix4x4 trans = Matrix4x4.CreateTranslation(x, yOffset, z);
                Instances.Add(new MeshInstance3D
                {
                    Transform = scaleM * rot * trans,
                    Material = material,
                    ObjectId = baseObjectId + (uint)i,
                });
            }
        }
    }
}

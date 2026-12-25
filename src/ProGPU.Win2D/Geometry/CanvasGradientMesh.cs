using System.Collections.Generic;
using System.Numerics;
using ProGPU.Vector;
using Windows.Foundation;
using Windows.UI;
using Color = Windows.UI.Color;

namespace Microsoft.Graphics.Canvas.Geometry;

public enum CanvasGradientMeshPatchEdge
{
    Aliased = 0,
    Antialiased = 1,
    AliasedAndInflated = 2
}

public struct CanvasGradientMeshPatch
{
    public Vector2 Point00;
    public Vector2 Point01;
    public Vector2 Point02;
    public Vector2 Point03;
    public Vector2 Point10;
    public Vector2 Point11;
    public Vector2 Point12;
    public Vector2 Point13;
    public Vector2 Point20;
    public Vector2 Point21;
    public Vector2 Point22;
    public Vector2 Point23;
    public Vector2 Point30;
    public Vector2 Point31;
    public Vector2 Point32;
    public Vector2 Point33;

    public Vector4 Color00;
    public Vector4 Color03;
    public Vector4 Color30;
    public Vector4 Color33;

    public CanvasGradientMeshPatchEdge Edge00To03;
    public CanvasGradientMeshPatchEdge Edge03To33;
    public CanvasGradientMeshPatchEdge Edge33To30;
    public CanvasGradientMeshPatchEdge Edge30To00;
}

/// <summary>
/// Cross-platform Win2D bicubic tensor/Coons gradient mesh.
/// </summary>
public sealed class CanvasGradientMesh : IDisposable
{
    private readonly CanvasGradientMeshPatch[] _patches;
    private bool _isDisposed;

    public CanvasGradientMesh(
        ICanvasResourceCreator resourceCreator,
        CanvasGradientMeshPatch[] patches)
    {
        ArgumentNullException.ThrowIfNull(resourceCreator);
        ArgumentNullException.ThrowIfNull(patches);
        Device = resourceCreator.Device ??
            throw new ArgumentException(
                "The resource creator did not provide a CanvasDevice.",
                nameof(resourceCreator));
        if (Device.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(resourceCreator));
        }

        _patches = (CanvasGradientMeshPatch[])patches.Clone();
    }

    public CanvasDevice Device { get; }

    public CanvasGradientMeshPatch[] Patches
    {
        get
        {
            ThrowIfDisposed();
            return (CanvasGradientMeshPatch[])_patches.Clone();
        }
    }

    public static CanvasGradientMeshPatch CreateCoonsPatch(
        Vector2[] points,
        Vector4[] colors,
        CanvasGradientMeshPatchEdge[] edges)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(colors);
        ArgumentNullException.ThrowIfNull(edges);
        if (points.Length != 12)
        {
            throw new ArgumentException("A Coons patch requires 12 boundary points.", nameof(points));
        }
        if (colors.Length != 4)
        {
            throw new ArgumentException("A Coons patch requires 4 corner colors.", nameof(colors));
        }
        if (edges.Length != 4)
        {
            throw new ArgumentException("A Coons patch requires 4 edge flags.", nameof(edges));
        }

        Vector2 p00 = points[0], p01 = points[1], p02 = points[2], p03 = points[3];
        Vector2 p13 = points[4], p23 = points[5], p33 = points[6];
        Vector2 p32 = points[7], p31 = points[8], p30 = points[9];
        Vector2 p20 = points[10], p10 = points[11];

        // Standard Coons interior bicubic control points
        Vector2 p11 = (-4f * p00 + 6f * (p01 + p10) - 2f * (p03 + p30) + 3f * (p31 + p13) - p33) / 9f;
        Vector2 p12 = (-4f * p03 + 6f * (p02 + p13) - 2f * (p00 + p33) + 3f * (p32 + p10) - p30) / 9f;
        Vector2 p21 = (-4f * p30 + 6f * (p31 + p20) - 2f * (p33 + p00) + 3f * (p01 + p23) - p03) / 9f;
        Vector2 p22 = (-4f * p33 + 6f * (p32 + p23) - 2f * (p30 + p03) + 3f * (p02 + p20) - p00) / 9f;

        return new CanvasGradientMeshPatch
        {
            Point00 = p00, Point01 = p01, Point02 = p02, Point03 = p03,
            Point10 = p10, Point11 = p11, Point12 = p12, Point13 = p13,
            Point20 = p20, Point21 = p21, Point22 = p22, Point23 = p23,
            Point30 = p30, Point31 = p31, Point32 = p32, Point33 = p33,
            Color00 = colors[0],
            Color03 = colors[1],
            Color33 = colors[2],
            Color30 = colors[3],
            Edge00To03 = edges[0],
            Edge03To33 = edges[1],
            Edge33To30 = edges[2],
            Edge30To00 = edges[3]
        };
    }

    public static CanvasGradientMeshPatch CreateCoonsPatch(
        Vector2[] points,
        Color[] colors,
        CanvasGradientMeshPatchEdge[] edges)
    {
        ArgumentNullException.ThrowIfNull(colors);
        var hdr = new Vector4[colors.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            hdr[i] = new Vector4(
                colors[i].R / 255f,
                colors[i].G / 255f,
                colors[i].B / 255f,
                colors[i].A / 255f);
        }
        return CreateCoonsPatch(points, hdr, edges);
    }

    public static CanvasGradientMeshPatch CreateTensorPatch(
        Vector2[] points,
        Vector4[] colors,
        CanvasGradientMeshPatchEdge[] edges)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(colors);
        ArgumentNullException.ThrowIfNull(edges);
        if (points.Length != 16)
        {
            throw new ArgumentException("A tensor patch requires 16 control points.", nameof(points));
        }
        if (colors.Length != 4)
        {
            throw new ArgumentException("A tensor patch requires 4 corner colors.", nameof(colors));
        }
        if (edges.Length != 4)
        {
            throw new ArgumentException("A tensor patch requires 4 edge flags.", nameof(edges));
        }

        return new CanvasGradientMeshPatch
        {
            Point00 = points[0],  Point01 = points[1],  Point02 = points[2],  Point03 = points[3],
            Point10 = points[4],  Point11 = points[5],  Point12 = points[6],  Point13 = points[7],
            Point20 = points[8],  Point21 = points[9],  Point22 = points[10], Point23 = points[11],
            Point30 = points[12], Point31 = points[13], Point32 = points[14], Point33 = points[15],
            Color00 = colors[0],
            Color03 = colors[1],
            Color33 = colors[2],
            Color30 = colors[3],
            Edge00To03 = edges[0],
            Edge03To33 = edges[1],
            Edge33To30 = edges[2],
            Edge30To00 = edges[3]
        };
    }

    public static CanvasGradientMeshPatch CreateTensorPatch(
        Vector2[] points,
        Color[] colors,
        CanvasGradientMeshPatchEdge[] edges)
    {
        ArgumentNullException.ThrowIfNull(colors);
        var hdr = new Vector4[colors.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            hdr[i] = new Vector4(
                colors[i].R / 255f,
                colors[i].G / 255f,
                colors[i].B / 255f,
                colors[i].A / 255f);
        }
        return CreateTensorPatch(points, hdr, edges);
    }

    public Rect GetBounds(ICanvasResourceCreator resourceCreator) =>
        GetBounds(resourceCreator, Matrix3x2.Identity);

    public Rect GetBounds(
        ICanvasResourceCreator resourceCreator,
        Matrix3x2 transform)
    {
        ThrowIfDisposed();
        CanvasContract.ValidateImageResourceCreator(resourceCreator, Device);
        if (!CanvasContract.IsFinite(transform))
        {
            throw new ArgumentOutOfRangeException(nameof(transform));
        }
        if (_patches.Length == 0)
        {
            return Rect.Empty;
        }

        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        for (int i = 0; i < _patches.Length; i++)
        {
            ref readonly CanvasGradientMeshPatch p = ref _patches[i];
            ReadOnlySpan<Vector2> pts =
            [
                p.Point00, p.Point01, p.Point02, p.Point03,
                p.Point10, p.Point11, p.Point12, p.Point13,
                p.Point20, p.Point21, p.Point22, p.Point23,
                p.Point30, p.Point31, p.Point32, p.Point33
            ];
            for (int k = 0; k < pts.Length; k++)
            {
                Vector2 t = Vector2.Transform(pts[k], transform);
                if (t.X < minX) minX = t.X;
                if (t.Y < minY) minY = t.Y;
                if (t.X > maxX) maxX = t.X;
                if (t.Y > maxY) maxY = t.Y;
            }
        }
        return new Rect(minX, minY, maxX - minX, maxY - minY);
    }

    internal ProGPU.Scene.VertexMesh2D? TessellateForGpu(int subdivisions = 8)
    {
        ThrowIfDisposed();
        if (_patches.Length == 0)
        {
            return null;
        }
        int grid = Math.Clamp(subdivisions, 2, 32);
        var positions = new List<Vector2>();
        var colors = new List<Vector4>();
        var indices = new List<ushort>();

        for (int pi = 0; pi < _patches.Length; pi++)
        {
            ref readonly CanvasGradientMeshPatch patch = ref _patches[pi];
            int baseIndex = positions.Count;
            for (int iy = 0; iy <= grid; iy++)
            {
                float v = (float)iy / grid;
                for (int ix = 0; ix <= grid; ix++)
                {
                    float u = (float)ix / grid;
                    positions.Add(EvaluatePatchPosition(patch, u, v));
                    colors.Add(EvaluatePatchColor(patch, u, v));
                }
            }

            int stride = grid + 1;
            for (int iy = 0; iy < grid; iy++)
            {
                for (int ix = 0; ix < grid; ix++)
                {
                    ushort v00 = (ushort)(baseIndex + iy * stride + ix);
                    ushort v10 = (ushort)(v00 + 1);
                    ushort v01 = (ushort)(v00 + stride);
                    ushort v11 = (ushort)(v01 + 1);
                    indices.Add(v00); indices.Add(v10); indices.Add(v11);
                    indices.Add(v00); indices.Add(v11); indices.Add(v01);
                }
            }
        }

        return new ProGPU.Scene.VertexMesh2D(
            ProGPU.Scene.VertexMeshTopology.Triangles,
            positions.ToArray(),
            default,
            colors.ToArray(),
            indices.ToArray());
    }

    internal void ValidateDevice(CanvasDevice requiredDevice)
    {
        ThrowIfDisposed();
        if (!ReferenceEquals(Device, requiredDevice))
        {
            throw new ArgumentException(
                "CanvasGradientMesh must belong to the drawing-session device.");
        }
    }

    public void Dispose()
    {
        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private static Vector2 EvaluatePatchPosition(in CanvasGradientMeshPatch p, float u, float v)
    {
        float bu0 = (1f - u) * (1f - u) * (1f - u);
        float bu1 = 3f * u * (1f - u) * (1f - u);
        float bu2 = 3f * u * u * (1f - u);
        float bu3 = u * u * u;

        float bv0 = (1f - v) * (1f - v) * (1f - v);
        float bv1 = 3f * v * (1f - v) * (1f - v);
        float bv2 = 3f * v * v * (1f - v);
        float bv3 = v * v * v;

        Vector2 r0 = p.Point00 * bu0 + p.Point01 * bu1 + p.Point02 * bu2 + p.Point03 * bu3;
        Vector2 r1 = p.Point10 * bu0 + p.Point11 * bu1 + p.Point12 * bu2 + p.Point13 * bu3;
        Vector2 r2 = p.Point20 * bu0 + p.Point21 * bu1 + p.Point22 * bu2 + p.Point23 * bu3;
        Vector2 r3 = p.Point30 * bu0 + p.Point31 * bu1 + p.Point32 * bu2 + p.Point33 * bu3;
        return r0 * bv0 + r1 * bv1 + r2 * bv2 + r3 * bv3;
    }

    private static Vector4 EvaluatePatchColor(in CanvasGradientMeshPatch p, float u, float v)
    {
        Vector4 top = Vector4.Lerp(p.Color00, p.Color03, u);
        Vector4 bottom = Vector4.Lerp(p.Color30, p.Color33, u);
        return Vector4.Lerp(top, bottom, v);
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasGradientMesh));
        }
    }
}

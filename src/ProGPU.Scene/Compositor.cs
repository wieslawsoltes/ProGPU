using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;
using ProGPU.Backend;
using ProGPU.Text;
using ProGPU.Vector;
using ProGPU.Compute;
using ProGPU.Scene.Extensions;
using Color = Silk.NET.WebGPU.Color;

namespace ProGPU.Scene;

[StructLayout(LayoutKind.Explicit, Size = 256)]
public struct GpuBrush
{
    [FieldOffset(0)] public uint Type;             // 0 = Solid, 1 = Linear, 2 = Radial, 5 = Two-point conical, 6 = Sweep, 7 = Perlin noise, 8 = 8x8 tile, 9 = Path gradient
    [FieldOffset(4)] public float Opacity;
    [FieldOffset(8)] public Vector2 StartPoint;
    [FieldOffset(16)] public Vector2 EndPoint;
    [FieldOffset(24)] public Vector2 Center;
    [FieldOffset(32)] public float Radius;
    [FieldOffset(36)] public uint StopCount;
    [FieldOffset(40)] public float RadiusY;
    [FieldOffset(44)] public uint SpreadMethod;
    [FieldOffset(48)] public uint ColorInterpolationMode;
    [FieldOffset(52)] public uint StopOffset;
    [FieldOffset(64)] public Vector4 Color0;
    [FieldOffset(80)] public Vector4 Color1;
    [FieldOffset(96)] public Vector4 Color2;
    [FieldOffset(112)] public Vector4 Color3;
    [FieldOffset(128)] public Vector4 Color4;
    [FieldOffset(144)] public Vector4 Color5;
    [FieldOffset(160)] public Vector4 Color6;
    [FieldOffset(176)] public Vector4 Color7;
    [FieldOffset(192)] public Vector4 Offsets;
    [FieldOffset(208)] public Vector4 Offsets1;
    [FieldOffset(224)] public Vector4 CoordinateTransform0;
    [FieldOffset(240)] public Vector4 CoordinateTransform1;
}

[StructLayout(LayoutKind.Explicit, Size = 32)]
public struct GpuTextStyle
{
    [FieldOffset(0)] public Vector4 Color;
    [FieldOffset(16)] public uint TextRenderingMode;
    [FieldOffset(20)] public uint Pad0;
    [FieldOffset(24)] public uint Pad1;
    [FieldOffset(28)] public uint Pad2;
}

[StructLayout(LayoutKind.Explicit, Size = 32)]
public struct GpuGradientStop
{
    [FieldOffset(0)] public Vector4 Color;
    [FieldOffset(16)] public float Offset;
}

[StructLayout(LayoutKind.Explicit, Size = 224)]
public struct GpuUniforms
{
    [FieldOffset(0)] public Matrix4x4 Projection;
    [FieldOffset(64)] public Matrix4x4 Mvp;
    [FieldOffset(128)] public Matrix4x4 View;
    [FieldOffset(192)] public Vector2 CanvasSize;
    [FieldOffset(200)] public float DpiScale;
    [FieldOffset(204)] public float Pad0;
    [FieldOffset(208)] public Vector2 RenderOrigin;
    [FieldOffset(216)] public Vector2 Pad1;
}

[StructLayout(LayoutKind.Explicit, Size = 96)]
internal struct MaskSamplingUniforms : IEquatable<MaskSamplingUniforms>
{
    [FieldOffset(0)] public Vector4 Coordinate0;
    [FieldOffset(16)] public Vector4 Coordinate1;
    [FieldOffset(32)] public Vector4 Bounds;
    [FieldOffset(48)] public Vector4 CornerRadiiX;
    [FieldOffset(64)] public Vector4 CornerRadiiY;
    [FieldOffset(80)] public Vector4 Options;

    public readonly bool Equals(MaskSamplingUniforms other) =>
        Coordinate0 == other.Coordinate0 &&
        Coordinate1 == other.Coordinate1 &&
        Bounds == other.Bounds &&
        CornerRadiiX == other.CornerRadiiX &&
        CornerRadiiY == other.CornerRadiiY &&
        Options == other.Options;

    public override readonly bool Equals(object? obj) =>
        obj is MaskSamplingUniforms other && Equals(other);

    public override readonly int GetHashCode() =>
        HashCode.Combine(
            Coordinate0,
            Coordinate1,
            Bounds,
            CornerRadiiX,
            CornerRadiiY,
            Options);
}

[StructLayout(LayoutKind.Explicit, Size = 96)]
internal struct AdvancedBlendSamplingUniforms
{
    [FieldOffset(0)] public Vector2 SourceOrigin;
    [FieldOffset(8)] public Vector2 SourceExtent;
    [FieldOffset(16)] public uint BlendMode;
    [FieldOffset(20)] public uint OperationKind;
    [FieldOffset(24)] public uint RasterOperationCode;
    [FieldOffset(28)] public uint PatternKind;
    [FieldOffset(32)] public Vector4 PatternColor;
    [FieldOffset(48)] public Vector4 PatternBackgroundColor;
    [FieldOffset(64)] public Vector2 PatternOrigin;
    [FieldOffset(72)] public uint PatternMaskLow;
    [FieldOffset(76)] public uint PatternMaskHigh;
    [FieldOffset(80)] public uint PatternFlags;
    [FieldOffset(88)] public Vector2 PatternTextureExtent;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct GpuHatchRecord
{
    public uint StartSegment;
    public uint SegmentCount;
    public float MinX;
    public float MinY;
    public float MaxX;
    public float MaxY;
    public uint Pad0;
    public uint Pad1;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct GpuHatchSegment
{
    public Vector2 P0;
    public Vector2 P1;
    public Vector2 P2;
    public Vector2 P3;
    public uint SegmentType;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct GpuAcisEdge
{
    public Vector4 P0; // p0.xyz = start coordinate, p0.w = unused
    public Vector4 P1; // p1.xyz = end coordinate, p1.w = unused
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct GpuAcisRecord
{
    public Matrix4x4 Transform;
    public Vector4 Color;
    public uint StartEdge;
    public uint EdgeCount;
    public float PenThickness;
    public float Opacity;
}

public struct CompositorMetrics
{
    public double FrameTimeMs;
    public double VisualTreeCompileTimeMs;
    public double GpuUploadTimeMs;
    public double RenderPassTimeMs;
    public uint RenderTargetWidth;
    public uint RenderTargetHeight;
    public float DpiScale;
    public string? PresentationPath;
    public int DrawCallsCount;
    public int RecordedCommandCount;
    public int RecordedCommandCapacity;
    public int RetainedCompositionPictureCount;
    public long RetainedCompositionPictureHits;
    public long RetainedCompositionPictureMisses;
    public long RetainedCompositionPictureCompilations;
    public long RetainedCompositionServerBackendRenderCount;
    public int RetainedCompositionSceneCount;
    public int RetainedCompositionSceneNodeCount;
    public int RetainedCompositionFallbackNodeCount;
    public int RetainedCompositionCustomVisualNodeCount;
    public long RetainedCompositionCustomVisualCompilations;
    public long RetainedCompositionSceneFullSynchronizations;
    public long RetainedCompositionSceneIncrementalSynchronizations;
    public long RetainedCompositionTopologySynchronizations;
    public long RetainedCompositionAdornerSynchronizations;
    public long RetainedCompositionSceneUnchangedReuses;
    public long RetainedCompositionLayoutClipSynchronizations;
    public long RetainedCompositionGeometryClipSynchronizations;
    public long RetainedCompositionBitmapCacheSynchronizations;
    public long RetainedCompositionEffectSynchronizations;
    public long RetainedCompositionOpacityMaskSynchronizations;
    public long RetainedCompositionInheritedDrawingOptionsSynchronizations;
    public long RetainedCompositionComplexAppearanceSynchronizations;
    public int IncrementalScenePageCount;
    public int IncrementalScenePageHits;
    public int IncrementalScenePageMisses;
    public int IncrementalScenePageCompilations;
    public int IncrementalScenePageReusedArrays;
    public long IncrementalScenePageBytes;
    public string? IncrementalScenePageRejectReason;
    public string? IncrementalScenePageMissReason;
    public int IncrementalSceneUploadPageWrites;
    public long IncrementalSceneUploadBytes;
    public long IncrementalSceneUploadShadowBytes;
    public long IncrementalSceneVectorVertexUploadBytes;
    public long IncrementalSceneVectorIndexUploadBytes;
    public long IncrementalSceneTextVertexUploadBytes;
    public long IncrementalSceneTextureVertexUploadBytes;
    public long IncrementalSceneTextureIndexUploadBytes;
    public long IncrementalSceneBrushUploadBytes;
    public long IncrementalSceneTextStyleUploadBytes;
    public long IncrementalSceneGradientStopUploadBytes;
    public int SceneUploadBatchCount;
    public int SceneUploadCopyCount;
    public ulong SceneUploadArenaBytes;
    public int VectorVerticesCount;
    public int VectorIndicesCount;
    public int TextVerticesCount;
    public int ActiveTextStyleCount;
    public int LegacyTextVertexCount;
    public int PathAtlasCachedCount;
    public long PathAtlasCpuCacheBytes;
    public ulong GlyphAtlasTextureBytes;
    public ulong ColorGlyphAtlasTextureBytes;
    public int BitmapGlyphMetricCacheCount;
    public long BitmapGlyphDecodedPixelBytes;
    public ulong BitmapGlyphMetricEvictions;
    public ulong GlyphUniformStagingBytes;
    public ulong GlyphUniformUploadBytes;
    public ulong GlyphCoverageStagingBytes;
    public ulong GlyphOutlineGpuBytes;
    public ulong PathAtlasTextureBytes;
    public int PathAtlasCurrentFramePathCount;
    public ulong PathAtlasCurrentFrameCoverageBytes;
    public ulong PathAtlasCachedCoverageBytes;
    public ulong PathAtlasCachedPaddedCoverageBytes;
    public uint PathAtlasGrowthCount;
    public uint PathAtlasAvoidedGrowthCount;
    public uint PathAtlasShrinkCount;
    public uint PathAtlasFramesSinceResize;
    public ulong SceneBufferBytes;
    public ulong BrushStorageBufferBytes;
    public ulong TextStyleStorageBufferBytes;
    public ulong GradientStopStorageBufferBytes;
    public ulong EffectParameterBufferBytes;
    public uint PathRasterStagingBytes;
    public uint PathPeakRasterStagingBytes;
    public uint PathPeakRasterWidth;
    public uint PathPeakRasterHeight;
    public uint GlyphAtlasSize;
    public uint GlyphAtlasMaximumSize;
    public uint ColorGlyphAtlasSize;
    public uint ColorGlyphAtlasMaximumSize;
    public uint PathAtlasSize;
    public uint PathAtlasWidth;
    public uint PathAtlasHeight;
    public uint PathAtlasMaximumSize;
    public int GlyphOutlineCompiledCount;
    public int GlyphOutlineRecordCapacity;
    public int GlyphOutlineSegmentCount;
    public int GlyphOutlineSegmentCapacity;
    public ulong GlyphOutlineUploadWrites;
    public ulong GlyphUniformUploadWrites;
    public ulong GlyphRasterBatchSubmissions;
    public ulong GlyphRasterBindGroupCreations;
    public ulong GlyphRasterComputePasses;
    public int GlyphLastBatchNewGlyphCount;
    public int ActiveBrushCount;
    public int ActiveGradientStopCount;
    public int EffectShaderCount;
    public int EffectPipelineCount;
    public int SceneShaderCount;
    public int SceneRenderPipelineCount;
    public int SceneComputePipelineCount;
    public int BaseBindGroupLayoutCount;
    public int BasePipelineLayoutCount;
    public int BaseBindGroupCount;
    public int PersistentTextureBindGroupCount;
    public int MaskBindGroupCount;
    public int AnalyticMaskBindGroupCount;
    public int MaskRenderBindGroupCount;
    public int MaskTexturePoolCount;
    public int MaskTextureRetentionLimit;
    public int MaskTexturePeakDemand;
    public int AffineRectangleMaskPeakDemand;
    public int RoundedGeometryMaskPeakDemand;
    public int NonAxisAlignedCanonicalGeometryMaskPeakDemand;
    public int GeneralGeometryMaskPeakDemand;
    public int OpacityMaskPeakDemand;
    public float CanonicalGeometryMaskMinimumOffAxis;
    public float CanonicalGeometryMaskMaximumOffAxis;
    public ulong MaskTexturePoolBytes;
    public ulong MaskRenderScratchTextureBytes;
    public int MaskRenderPassCount;
    public int MaskRenderDrawCallCount;
    public ulong MaskCopyBytes;
    public ulong EffectTextureBytes;
    public ulong LayerTextureBytes;
    public ulong AdvancedBlendScratchTextureBytes;
    public ulong AdvancedBlendSourceTextureBytes;
    public ulong AdvancedBlendTextureBytes;
    public ulong RasterPresentationTextureBytes;
    public ulong WavefrontTextureBytes;
    public ulong MsaaTextureBytes;
    public ulong TrackedIntermediateTextureBytes;
    public bool SceneCacheHit;
    public bool RenderBundleCacheHit;
    public bool RenderBundleRecorded;
    public int RenderBundleDrawCallCount;
    public bool GpuHitTestingEnabled;
    public string? SceneCacheMissReason;
}

public readonly record struct SceneBandRange(int BandIndex, uint Y0, uint Y1)
{
    public uint Height => Y1 > Y0 ? Y1 - Y0 : 0u;
}

public static class SceneBandPartitioner
{
    public static uint[] ComputeBandSplits(
        uint height,
        int requestedBands,
        uint align = 16u,
        uint minBandHeight = 64u)
    {
        if (height == 0u)
        {
            return [0u, 0u];
        }
        uint safeMin = minBandHeight == 0u ? 1u : minBandHeight;
        uint maxBands = height >= safeMin ? height / safeMin : 1u;
        uint bands = requestedBands <= 1 ? 1u : (uint)requestedBands;
        if (bands > maxBands)
        {
            bands = maxBands;
        }
        if (bands <= 1u)
        {
            return [0u, height];
        }
        uint safeAlign = align == 0u ? 1u : align;
        var splits = new uint[bands + 1u];
        splits[0] = 0u;
        for (uint i = 1u; i < bands; i++)
        {
            uint raw = (uint)(((ulong)height * i) / bands);
            uint aligned = (raw / safeAlign) * safeAlign;
            uint minY = splits[i - 1u] + safeMin;
            uint remaining = (bands - i) * safeMin;
            uint maxY = height > remaining ? height - remaining : minY;
            splits[i] = aligned < minY ? minY : (aligned > maxY ? maxY : aligned);
        }
        splits[bands] = height;
        return splits;
    }

    public static List<SceneBandRange> GetActiveBands(
        ReadOnlySpan<uint> splits,
        int? dirtyTop = null,
        int? dirtyBottom = null)
    {
        var active = new List<SceneBandRange>(Math.Max(0, splits.Length - 1));
        for (int i = 0; i + 1 < splits.Length; i++)
        {
            uint y0 = splits[i];
            uint y1 = splits[i + 1];
            if (y1 <= y0)
            {
                continue;
            }
            if (dirtyTop.HasValue && dirtyBottom.HasValue &&
                ((long)y1 <= dirtyTop.Value || (long)y0 >= dirtyBottom.Value))
            {
                continue;
            }
            active.Add(new SceneBandRange(i, y0, y1));
        }
        return active;
    }
}

public readonly record struct RenderTargetViewport(float X, float Y, float Width, float Height)
{
    public bool IsValid =>
        float.IsFinite(X) &&
        float.IsFinite(Y) &&
        float.IsFinite(Width) &&
        float.IsFinite(Height) &&
        Width > 0f &&
        Height > 0f;

    public static RenderTargetViewport Full(uint width, uint height)
    {
        return new RenderTargetViewport(
            0f,
            0f,
            Math.Max(1u, width),
            Math.Max(1u, height));
    }

    public RenderTargetViewport Clamp(uint renderTargetWidth, uint renderTargetHeight)
    {
        float targetWidth = Math.Max(1u, renderTargetWidth);
        float targetHeight = Math.Max(1u, renderTargetHeight);
        float x = ClampFinite(X, 0f, MathF.Max(0f, targetWidth - 1f));
        float y = ClampFinite(Y, 0f, MathF.Max(0f, targetHeight - 1f));
        float width = IsPositiveFinite(Width)
            ? Width
            : targetWidth - x;
        float height = IsPositiveFinite(Height)
            ? Height
            : targetHeight - y;

        width = Math.Clamp(width, 1f, MathF.Max(1f, targetWidth - x));
        height = Math.Clamp(height, 1f, MathF.Max(1f, targetHeight - y));

        return new RenderTargetViewport(x, y, width, height);
    }

    private static bool IsPositiveFinite(float value)
    {
        return float.IsFinite(value) && value > 0f;
    }

    private static float ClampFinite(float value, float min, float max)
    {
        return float.IsFinite(value) ? Math.Clamp(value, min, max) : min;
    }
}

public unsafe partial class Compositor : IDisposable
{
    private const float MaximumGlyphAtlasRasterSize = 128f;
    public enum VectorRenderingEngine
    {
        Atlas,
        Wavefront
    }

    private VectorRenderingEngine _vectorEngine;
    private WavefrontVectorEngine? _wavefrontEngine;
    private GpuTexture? _wavefrontColorTexture;
    private GpuBuffer? _wavefrontQuadVertexBuffer;
    private GpuBuffer? _wavefrontQuadIndexBuffer;
    private BindGroup* _wavefrontTextureBindGroup;
    private uint _wavefrontTextureBindGroupGeneration;
    private bool _wavefrontFrameEnabled;
    private int _wavefrontFramePathCount;

    public VectorRenderingEngine VectorEngine
    {
        get => _vectorEngine;
        set
        {
            if (_vectorEngine == value)
            {
                return;
            }

            _vectorEngine = value;
            _compiledSceneReusable = false;
        }
    }

    private sealed class PathAtlasCapacityExceededException : InvalidOperationException
    {
        public static PathAtlasCapacityExceededException Instance { get; } = new();

        private PathAtlasCapacityExceededException()
            : base("PathAtlas compilation transaction requires a bounded retry.")
        {
        }
    }

    private sealed class WavefrontFrameFallbackException : InvalidOperationException
    {
        public static WavefrontFrameFallbackException Instance { get; } = new();

        private WavefrontFrameFallbackException()
            : base("The experimental Wavefront engine requires an Atlas frame fallback for this command stream.")
        {
        }
    }

    private sealed class RasterOperationPresentationFallbackException : InvalidOperationException
    {
        public static RasterOperationPresentationFallbackException Instance { get; } = new();

        private RasterOperationPresentationFallbackException()
            : base("Ternary raster operations require bindable presentation composition.")
        {
        }
    }

    private static InvalidOperationException CreatePathAtlasTerminalException(
        PathAtlas atlas) =>
        new(
            $"PathAtlas could not preserve valid coordinates while compiling the frame. " +
            $"The live path set does not fit in the configured {atlas.AtlasWidth}x{atlas.AtlasHeight} atlas " +
            $"after a reset ({atlas.CachedPathCount} cached paths, " +
            $"{atlas.CurrentFramePathCount} used this frame, " +
            $"{atlas.CurrentFrameCoverageBytes} live coverage bytes, " +
            $"largest raster observed {atlas.PeakRasterWidth}x{atlas.PeakRasterHeight}; " +
            $"rectangles: {atlas.DescribeCurrentFrameRasterRectangles()}).");

    internal const int MaxBrushes = 8192;
    internal const int MaxGradientStops = 65536;
    private const int PerlinNoiseTableEntryCount = 512;
    private const int MaxCachedPerlinNoiseTables = 16;
    private const int RetainedTextLayoutCompilationGenerations = 2;
    private const int MaxCachedTextLayouts = 1024;
    private const int MaxCachedTextLayoutGlyphs = 32768;
    private const int MaxPooledTextLayouts = 256;
    private const int MaxPooledTextLayoutGlyphCapacity = 256;
    private const float StrokeEpsilon = 0.0001f;
    private const float AliasedShapeTypeOffset = 1000f;
    private const float ArcSdfShapeType = 12f;
    private const float TriangleSdfShapeType = 13f;
    private const float QuadrilateralSdfShapeType = 14f;
    private const float QuadrilateralStripSdfShapeType = 15f;
    private const float QuadrilateralStripStartSdfShapeType = 16f;
    private const float QuadrilateralStripEndSdfShapeType = 17f;
    private const float VertexMeshShapeType = 18f;
    private const float SquarePointHairlineShapeType = 19f;
    private const float RoundPointHairlineShapeType = 20f;
    private const float DotGridShapeType = 21f;
    private const float DeviceDotGridShapeType = 25f;
    private const float HairlineCapShapeType = 22f;
    private const float HairlineJoinShapeType = 23f;
    private const float AffineRoundCapShapeType = 24f;
    private const int DirectRoundedMinimumCornerSegmentCount = 8;
    private const int DirectRoundedMaximumCornerSegmentCount = 128;
    private const float DirectRoundedMaximumDeviceChordError = 0.25f;
    private const float AffineStrokeArcMaxAngleRadians = MathF.PI / 24f;
    private const int MinimumAffineBezierSegments = 24;
    private const int MaximumAffineBezierSegments = 1024;
    private const double AffineBezierMaxDeviceError = 0.25;
    private const float AnalyticPrimitiveAntialiasPaddingPixels = 1.5f;
    // Matches Skia grayscale edge weight for axis-aligned vector glyphs rasterized at 8x8 coverage.
    private const float SmallTextPathCoverageGamma = 0.72f;
    private const float LargeTextPathCoverageGamma = 0.5f;
    private const float LargeTextPathCoveragePixelThreshold = 24f;
    private const float TransformedTextPathCoverageGamma = 0.875f;
    private const int MaxCachedVectorGlyphPaths = 4096;
    // Baked local phases retain Skia-compatible coverage; device phases bound moving-text churn.
    private const float VectorGlyphSubpixelPhaseGrid = 128f;
    private const uint VectorGlyphDeviceSubpixelPhaseGrid = 4;

    private readonly record struct DirectRoundedRectangleContour(
        float Left,
        float Top,
        float Right,
        float Bottom,
        Vector4 CornerRadii)
    {
        public float Width => Right - Left;
        public float Height => Bottom - Top;
    }

    private readonly record struct StrokeCompileState(
        float LocalThickness,
        float LocalGeometryThickness,
        float LocalBoundsThickness,
        float DeviceThickness,
        bool RequiresAffineGeometry,
        bool IsHairline,
        bool IsFixedDevice)
    {
        public float EncodedThickness => IsHairline
            ? Pen.HairlineThickness
            : IsFixedDevice
                ? EncodeFixedDeviceStrokeThickness(DeviceThickness)
                : DeviceThickness;

        public float RetainedThickness => IsHairline
            ? Pen.HairlineThickness
            : LocalThickness;

        public bool IsValid =>
            float.IsFinite(LocalThickness) &&
            LocalThickness > 0f &&
            float.IsFinite(LocalGeometryThickness) &&
            LocalGeometryThickness > 0f &&
            float.IsFinite(LocalBoundsThickness) &&
            LocalBoundsThickness > 0f &&
            float.IsFinite(DeviceThickness) &&
            DeviceThickness > 0f;
    }

    private static float EncodeFixedDeviceStrokeThickness(float thickness) =>
        -MathF.Max(thickness + 1f, MathF.BitIncrement(1f));

    private readonly record struct VectorGlyphPathCacheKey(
        PathGeometry Outline,
        float EmScale,
        Vector2 RasterPhase,
        float ItalicSkew,
        float ScaleX,
        bool UsesSvgCoordinates);

    public struct StaticTextRecord
    {
        public RenderCommand Command;
        public Matrix4x4 Transform;
    }

    private static float EncodeShapeType(RenderCommand command, float shapeType)
    {
        return command.IsEdgeAliased ? shapeType + AliasedShapeTypeOffset : shapeType;
    }

    private static float EncodeShapeType(bool isEdgeAliased, float shapeType)
    {
        return isEdgeAliased ? shapeType + AliasedShapeTypeOffset : shapeType;
    }

    private static float EncodeTextFlags(
        bool useMvp,
        TextRenderingMode textRenderingMode,
        bool isColorGlyph = false,
        GlyphCoverageTransfer coverageTransfer = default)
    {
        var flags = textRenderingMode switch
        {
            TextRenderingMode.Aliased => useMvp ? -2f : -1f,
            TextRenderingMode.ClearType => useMvp ? 3f : 2f,
            _ => useMvp ? 1f : 0f
        };
        return (isColorGlyph ? flags + 8f : flags) + 16f * coverageTransfer.Encoding;
    }

    private static float ForceTextUseMvp(float encodedFlags)
    {
        return EncodeTextFlags(
            useMvp: true,
            DecodeTextRenderingMode(encodedFlags),
            IsColorTextFlags(encodedFlags)) + 16f * MathF.Floor(MathF.Max(encodedFlags, 0f) / 16f);
    }

    private static TextRenderingMode DecodeTextRenderingMode(float encodedFlags)
    {
        encodedFlags = DecodeBaseTextFlags(encodedFlags);
        if (encodedFlags < -0.5f)
        {
            return TextRenderingMode.Aliased;
        }

        if (encodedFlags > 1.5f)
        {
            return TextRenderingMode.ClearType;
        }

        return TextRenderingMode.Grayscale;
    }

    private static float StripCoverageTransfer(float encodedFlags) =>
        encodedFlags - 16f * MathF.Floor(MathF.Max(encodedFlags, 0f) / 16f);

    private static bool IsColorTextFlags(float encodedFlags) => StripCoverageTransfer(encodedFlags) > 5.5f;

    private static float DecodeBaseTextFlags(float encodedFlags) =>
        IsColorTextFlags(encodedFlags) ? StripCoverageTransfer(encodedFlags) - 8f : StripCoverageTransfer(encodedFlags);

    private static (byte SubpixelX, Vector2 SnappedLogicalPos) ResolveTextPlacement(
        Vector2 transformedPosition,
        float dpiScale,
        float rasterFontSize,
        bool isRotated,
        TextHintingMode textHintingMode)
    {
        if (textHintingMode == TextHintingMode.IntegerPixel)
        {
            if (isRotated || !IntegerGlyphRasterOrigin.TryResolve(transformedPosition, dpiScale, out Vector2 pixelOrigin))
                throw new NotSupportedException("Integer glyph raster origins require a finite axis-aligned physical frame.");
            return (0, pixelOrigin);
        }

        if (textHintingMode == TextHintingMode.Animated)
        {
            return (0, transformedPosition);
        }

        var transformedPhysicalPosition = transformedPosition * dpiScale;
        if (!isRotated && rasterFontSize <= 24f)
        {
            float screenX = transformedPhysicalPosition.X;
            float screenY = transformedPhysicalPosition.Y;
            float ipartX = MathF.Floor(screenX);
            float fpartX = screenX - ipartX;
            int subpixelIndex = (int)MathF.Round(fpartX * 4f);
            if (subpixelIndex == 4)
            {
                subpixelIndex = 0;
                ipartX += 1.0f;
            }

            var snapped = new Vector2(ipartX, MathF.Round(screenY)) / dpiScale;
            return ((byte)subpixelIndex, snapped);
        }

        if (!isRotated)
        {
            var snapped = new Vector2(
                MathF.Round(transformedPhysicalPosition.X),
                MathF.Round(transformedPhysicalPosition.Y)) / dpiScale;
            return (0, snapped);
        }

        return (0, transformedPosition);
    }

    private static (float DpiScale, float RasterFontSize, float AtlasToLogicalScale) ResolveTextRasterization(
        float fontSize,
        Matrix4x4 transform,
        float dpiScale,
        float staticZoom)
    {
        dpiScale = float.IsFinite(dpiScale) && dpiScale > 0f ? dpiScale : 1f;
        staticZoom = float.IsFinite(staticZoom) && staticZoom > 0f ? staticZoom : 1f;

        var transformScale = TransformMetrics.GetStrokeScale(transform);
        var untransformedPhysicalFontSize = fontSize * dpiScale;
        var targetRasterFontSize = untransformedPhysicalFontSize * transformScale * staticZoom;
        var rasterFontSize = ResolveGlyphRasterSize(targetRasterFontSize);
        var atlasToLogicalScale = untransformedPhysicalFontSize / MathF.Max(rasterFontSize, 0.0001f);
        return (dpiScale * staticZoom, rasterFontSize, atlasToLogicalScale);
    }

    private static float ResolveGlyphRasterSize(float targetRasterFontSize)
    {
        // Rasterize ordinary atlas text at its actual physical size. Coarsely
        // quantizing high-DPI UI text (for example 11 DIP * 3 = 33 px) and then
        // scaling the bitmap back to the requested size softens every edge. The
        // atlas remains bounded by its existing capacity/LRU policy. Keeping
        // common mobile display text (for example 26 DIP at DPR 3) in the glyph
        // atlas also lets viewport culling run before residency is requested;
        // exceptionally large text continues through the vector fallback.
        return Math.Clamp(targetRasterFontSize, 4f, MaximumGlyphAtlasRasterSize);
    }

    private readonly List<StaticTextRecord> _compiledTextRecords = new();
    private readonly GpuRenderCommandHitTestCacheBuilder _hitTestCacheBuilder;
    private GpuHitTestIndex? _lastHitTestIndex;
    private GpuHitTestDeviceIndex? _lastHitTestDeviceIndex;
    private bool _suspendHitTestCacheWrites;
    private Visual? _deferredHitTestRoot;
    private readonly List<Visual> _deferredHitTestExternalLayers = new();
    private Visual? _deferredHitTestToolTip;
    private bool _deferredHitTestPending;

    private bool ShouldCollectHitTestDuringRender =>
        Options.EnableGpuHitTesting && !Options.DeferGpuHitTestIndexToQuery;

    public CompositorMetrics Metrics { get; private set; }

    public GpuHitTestIndex? LastHitTestIndex
    {
        get
        {
            EnsureDeferredHitTestIndexBuilt();
            return _lastHitTestIndex;
        }
    }

    public GpuHitTestDeviceIndex? LastHitTestDeviceIndex
    {
        get
        {
            EnsureDeferredHitTestIndexBuilt();
            return _lastHitTestDeviceIndex;
        }
    }

    public bool TryHitTestPoint(Vector2 point, out GpuHitTestResult result)
    {
        EnsureDeferredHitTestIndexBuilt();
        if (_lastHitTestDeviceIndex == null)
        {
            result = default;
            return false;
        }

        return GpuHitTestEngine.TryHitTestPoint(_context, _pipelineCache, _lastHitTestDeviceIndex, point, out result);
    }

    public bool TryHitTestPointAll(
        Vector2 point,
        Span<GpuHitTestResult> results,
        out int hitCount,
        out GpuHitTestResult summary)
    {
        EnsureDeferredHitTestIndexBuilt();
        if (_lastHitTestDeviceIndex == null)
        {
            hitCount = 0;
            summary = default;
            return false;
        }

        return GpuHitTestEngine.TryHitTestPointAll(
            _context,
            _pipelineCache,
            _lastHitTestDeviceIndex,
            point,
            results,
            out hitCount,
            out summary);
    }

    public bool TryQueryHitTestBoundsAll(
        Vector2 min,
        Vector2 max,
        Span<GpuHitTestResult> results,
        out int hitCount,
        out GpuHitTestResult summary)
    {
        EnsureDeferredHitTestIndexBuilt();
        if (_lastHitTestDeviceIndex == null)
        {
            hitCount = 0;
            summary = default;
            return false;
        }

        return GpuHitTestEngine.TryQueryBoundsAll(
            _context,
            _pipelineCache,
            _lastHitTestDeviceIndex,
            min,
            max,
            results,
            out hitCount,
            out summary);
    }

    public bool TryQueryHitTestEllipseAll(
        Vector2 min,
        Vector2 max,
        Span<GpuHitTestResult> results,
        out int hitCount,
        out GpuHitTestResult summary)
    {
        EnsureDeferredHitTestIndexBuilt();
        if (_lastHitTestDeviceIndex == null)
        {
            hitCount = 0;
            summary = default;
            return false;
        }

        return GpuHitTestEngine.TryQueryEllipseAll(
            _context,
            _pipelineCache,
            _lastHitTestDeviceIndex,
            min,
            max,
            results,
            out hitCount,
            out summary);
    }

    private void SetLastHitTestIndex(GpuHitTestIndex index)
    {
        _lastHitTestDeviceIndex?.Dispose();
        _lastHitTestDeviceIndex = null;
        _lastHitTestIndex = index;

        if (GpuHitTestDeviceIndex.TryCreate(_context, index, out GpuHitTestDeviceIndex? deviceIndex))
        {
            _lastHitTestDeviceIndex = deviceIndex;
        }
    }

    private void ClearLastHitTestIndex()
    {
        _lastHitTestDeviceIndex?.Dispose();
        _lastHitTestDeviceIndex = null;
        _lastHitTestIndex = null;
    }

    private void ClearDeferredHitTestSnapshot()
    {
        _deferredHitTestPending = false;
        _deferredHitTestRoot = null;
        _deferredHitTestToolTip = null;
        _deferredHitTestExternalLayers.Clear();
    }

    private void ScheduleDeferredHitTestSnapshot(
        Visual root,
        IReadOnlyList<Visual>? externalLayers,
        Visual? activeToolTip)
    {
        _deferredHitTestRoot = root;
        _deferredHitTestToolTip = activeToolTip;
        _deferredHitTestExternalLayers.Clear();
        if (externalLayers != null)
        {
            for (int i = 0; i < externalLayers.Count; i++)
            {
                _deferredHitTestExternalLayers.Add(externalLayers[i]);
            }
        }
        _deferredHitTestPending = true;
    }

    private void EnsureDeferredHitTestIndexBuilt()
    {
        if (!_deferredHitTestPending ||
            _isDisposed ||
            !Options.EnableGpuHitTesting ||
            _deferredHitTestRoot == null)
        {
            return;
        }

        _deferredHitTestPending = false;
        bool savedSuspend = _suspendHitTestCacheWrites;
        _suspendHitTestCacheWrites = false;
        try
        {
            _hitTestCacheBuilder.Clear();
            CaptureVisualTreeHitTestOnly(_deferredHitTestRoot, Matrix4x4.Identity);
            for (int i = 0; i < _deferredHitTestExternalLayers.Count; i++)
            {
                CaptureVisualTreeHitTestOnly(_deferredHitTestExternalLayers[i], Matrix4x4.Identity);
            }
            if (_deferredHitTestToolTip != null)
            {
                CaptureVisualTreeHitTestOnly(_deferredHitTestToolTip, Matrix4x4.Identity);
            }
            PublishHitTestIndex();
        }
        finally
        {
            _suspendHitTestCacheWrites = savedSuspend;
        }
    }

    private void CaptureVisualTreeHitTestOnly(Visual visual, Matrix4x4 parentTransform)
    {
        if (!visual.IsVisible)
            return;
        if (visual is ISourceGeometryHitTestCommands)
        {
            _hitTestCacheBuilder.AddSourceVisual(visual, parentTransform,
                null, true, true, _sourceHitTestEmbeddedVisualObserver);
            return;
        }
        if (visual.Opacity <= 0.0001f)
            return;

        Matrix4x4 globalTransform = visual.GetLocalTransform() * parentTransform;
        bool hasClip = visual.ClipBounds.HasValue;
        bool hasOuterClip = visual.OuterClipBounds.HasValue;
        bool hasGeometryClip = visual.GeometryClip != null;
        VisualCompositeClip? localCompositeClip = visual.LocalCompositeClip;
        ReadOnlySpan<VisualCompositeClip> outerCompositeClips = visual.OuterCompositeClips;

        if (hasClip)
        {
            PushHitTestClip(visual.ClipBounds.GetValueOrDefault(), globalTransform);
        }
        if (hasOuterClip)
        {
            PushHitTestClip(visual.OuterClipBounds.GetValueOrDefault(), parentTransform);
        }
        if (localCompositeClip is { } localClip)
        {
            Matrix4x4 transform = localClip.Transform * globalTransform;
            if (localClip.Bounds.HasValue)
            {
                PushHitTestClip(localClip.Bounds.Value, transform);
            }
            else if (localClip.Geometry != null)
            {
                AddHitTestStateCommand(
                    new RenderCommand { Type = RenderCommandType.PushGeometryClip, Path = localClip.Geometry },
                    transform);
            }
        }
        for (int index = 0; index < outerCompositeClips.Length; index++)
        {
            VisualCompositeClip clip = outerCompositeClips[index];
            Matrix4x4 transform = clip.Transform * parentTransform;
            if (clip.Bounds.HasValue)
            {
                PushHitTestClip(clip.Bounds.Value, transform);
            }
            else if (clip.Geometry != null)
            {
                AddHitTestStateCommand(
                    new RenderCommand { Type = RenderCommandType.PushGeometryClip, Path = clip.Geometry },
                    transform);
            }
        }
        if (hasGeometryClip)
        {
            AddHitTestStateCommand(
                new RenderCommand { Type = RenderCommandType.PushGeometryClip, Path = visual.GeometryClip },
                globalTransform);
        }

        try
        {
            AddVisualHitTestBounds(visual, globalTransform);

            bool isTemplated = visual.HasTemplate;
            if (isTemplated && visual is ContainerVisual templatedContainer)
            {
                var templatedChildren = templatedContainer.Children;
                for (int index = 0; index < templatedChildren.Count; index++)
                {
                    CaptureVisualTreeHitTestOnly(templatedChildren[index], globalTransform);
                }
            }

            CaptureLocalCommandsHitTestOnly(visual, globalTransform);

            if (!isTemplated && visual is ContainerVisual container)
            {
                var children = container.Children;
                for (int index = 0; index < children.Count; index++)
                {
                    CaptureVisualTreeHitTestOnly(children[index], globalTransform);
                }
            }
        }
        finally
        {
            if (hasGeometryClip)
            {
                AddHitTestStateCommand(new RenderCommand { Type = RenderCommandType.PopGeometryClip }, Matrix4x4.Identity);
            }
            for (int index = outerCompositeClips.Length - 1; index >= 0; index--)
            {
                if (outerCompositeClips[index].Bounds.HasValue)
                    PopHitTestClip();
                else if (outerCompositeClips[index].Geometry != null)
                    AddHitTestStateCommand(new RenderCommand { Type = RenderCommandType.PopGeometryClip }, Matrix4x4.Identity);
            }
            if (localCompositeClip is { } localClipToPop)
            {
                if (localClipToPop.Bounds.HasValue)
                    PopHitTestClip();
                else if (localClipToPop.Geometry != null)
                    AddHitTestStateCommand(new RenderCommand { Type = RenderCommandType.PopGeometryClip }, Matrix4x4.Identity);
            }
            if (hasOuterClip) PopHitTestClip();
            if (hasClip) PopHitTestClip();
        }
    }

    private void CaptureLocalCommandsHitTestOnly(Visual node, Matrix4x4 globalTransform)
    {
        var owned = node as IOwnedRenderCommandCache;
        if (owned != null && !owned.HasRenderCommands)
        {
            return;
        }

        DrawingContext? ctx = null;
        bool returnPooled = false;
        if (owned != null)
        {
            ctx = owned.GetOrUpdateRenderCommandCache();
        }
        else if (node.GetType() == typeof(DrawingVisual) && node is DrawingVisual directDrawing)
        {
            ctx = directDrawing.Context;
        }
        else if (node.GetType() != typeof(ContainerVisual))
        {
            ctx = GetDrawingContext();
            returnPooled = true;
            node.OnRender(ctx);
        }

        if (ctx == null || ctx.Commands.Count == 0)
        {
            if (returnPooled && ctx != null)
            {
                ctx.Clear();
                ReleaseDrawingContext();
            }
            return;
        }

        try
        {
            var commands = ctx.Commands;
            for (int i = 0; i < commands.Count; i++)
            {
                RenderCommand cmd = commands[i];
                if (cmd.HitTestId == 0 && node is ISourceGeometryHitTestCommands)
                    cmd.HitTestId = node.HitTestId;
                Matrix4x4 activeTransform = cmd.UseGpuTransforms
                    ? Matrix4x4.Identity
                    : globalTransform;
                if (cmd.Type != RenderCommandType.DrawPath && cmd.Transform != default)
                {
                    activeTransform = cmd.Transform * activeTransform;
                }
                Matrix4x4 hitTransform = ResolveHitTestTransform(cmd, globalTransform, activeTransform);
                if (cmd.Type == RenderCommandType.DrawVisual && cmd.Visual != null)
                {
                    CaptureVisualTreeHitTestOnly(cmd.Visual, hitTransform);
                }
                else if (cmd.Type == RenderCommandType.DrawPicture && cmd.Picture != null)
                {
                    CapturePictureHitTestOnly(cmd.Picture, hitTransform);
                }
                else if (cmd.Type is RenderCommandType.PushClip or RenderCommandType.PopClip
                    or RenderCommandType.PushGeometryClip or RenderCommandType.PopGeometryClip
                    or RenderCommandType.PushOpacity or RenderCommandType.PopOpacity
                    or RenderCommandType.PushOpacityMask or RenderCommandType.PopOpacityMask
                    or RenderCommandType.PushBlendMode or RenderCommandType.PopBlendMode)
                {
                    AddHitTestStateCommand(cmd, hitTransform);
                }
                else
                {
                    AddHitTestDrawCommand(cmd, hitTransform, ctx);
                }
            }
        }
        finally
        {
            if (returnPooled)
            {
                ctx.MoveRetainedResourcesTo(_frameRetainedResources);
                ctx.Clear();
                ReleaseDrawingContext();
            }
        }
    }

    private void CapturePictureHitTestOnly(GpuPicture picture, Matrix4x4 parentTransform)
    {
        var commands = picture.RetainedCommands;
        for (int i = 0; i < commands.Count; i++)
        {
            RenderCommand cmd = commands[i];
            Matrix4x4 activeTransform = cmd.UseGpuTransforms
                ? Matrix4x4.Identity
                : parentTransform;
            if (cmd.Type != RenderCommandType.DrawPath && cmd.Transform != default)
            {
                activeTransform = cmd.Transform * activeTransform;
            }
            Matrix4x4 hitTransform = ResolveHitTestTransform(cmd, parentTransform, activeTransform);
            if (cmd.Type == RenderCommandType.DrawVisual && cmd.Visual != null)
            {
                CaptureVisualTreeHitTestOnly(cmd.Visual, hitTransform);
            }
            else if (cmd.Type == RenderCommandType.DrawPicture && cmd.Picture != null)
            {
                CapturePictureHitTestOnly(cmd.Picture, hitTransform);
            }
            else if (cmd.Type is RenderCommandType.PushClip or RenderCommandType.PopClip
                or RenderCommandType.PushGeometryClip or RenderCommandType.PopGeometryClip
                or RenderCommandType.PushOpacity or RenderCommandType.PopOpacity
                or RenderCommandType.PushOpacityMask or RenderCommandType.PopOpacityMask
                or RenderCommandType.PushBlendMode or RenderCommandType.PopBlendMode)
            {
                AddHitTestStateCommand(cmd, hitTransform);
            }
            else
            {
                AddHitTestDrawCommand(cmd, hitTransform, picture);
            }
        }
    }

    // The index the last compiled frame published, set aside while the next frame compiles: nothing is published
    // during compilation (or after a frame that fails), and a frame that collects exactly the same hit-test content
    // publishes this one again instead of building and uploading a copy.
    private GpuHitTestIndex? _reusableHitTestIndex;
    private GpuHitTestDeviceIndex? _reusableHitTestDeviceIndex;

    private void SetAsideLastHitTestIndex()
    {
        if (_lastHitTestIndex == null)
        {
            // Nothing was published since the last set-aside (a failed or retried frame): keep that one.
            ClearLastHitTestIndex();
            return;
        }

        ReleaseReusableHitTestIndex();
        _reusableHitTestIndex = _lastHitTestIndex;
        _reusableHitTestDeviceIndex = _lastHitTestDeviceIndex;
        _lastHitTestDeviceIndex = null;
        _lastHitTestIndex = null;
    }

    private void ReleaseReusableHitTestIndex()
    {
        _reusableHitTestDeviceIndex?.Dispose();
        _reusableHitTestDeviceIndex = null;
        _reusableHitTestIndex = null;
    }

    private void PublishHitTestIndex()
    {
        // Most frames while typing or blinking the caret hit-test exactly what the last one did.
        if (_reusableHitTestDeviceIndex != null && _hitTestCacheBuilder.Describes(_reusableHitTestIndex))
        {
            ClearLastHitTestIndex();
            _lastHitTestIndex = _reusableHitTestIndex;
            _lastHitTestDeviceIndex = _reusableHitTestDeviceIndex;
            _reusableHitTestIndex = null;
            _reusableHitTestDeviceIndex = null;
            return;
        }

        // The content changed, though often only the primitives or only the path segments.
        GpuHitTestIndex index;
        try { index = _hitTestCacheBuilder.BuildIndex(_reusableHitTestIndex); }
        finally { ReleaseReusableHitTestIndex(); }
        SetLastHitTestIndex(index);
    }

    private void AddHitTestCommand(RenderCommand command, Matrix4x4 transform)
    {
        if (Options.EnableGpuHitTesting && !_suspendHitTestCacheWrites)
        {
            _hitTestCacheBuilder.AddCommand(command, transform);
        }
    }

    private void AddHitTestCommand(RenderCommand command, Matrix4x4 transform, IRenderDataProvider provider)
    {
        if (Options.EnableGpuHitTesting && !_suspendHitTestCacheWrites)
        {
            _hitTestCacheBuilder.AddCommand(command, transform, provider);
        }
    }

    private void AddHitTestCommand(RenderCommand command, Matrix4x4 transform, int id)
    {
        if (Options.EnableGpuHitTesting && !_suspendHitTestCacheWrites)
        {
            _hitTestCacheBuilder.AddCommand(command, transform, id);
        }
    }

    private void PushHitTestClip(Rect clipBounds, Matrix4x4 transform)
    {
        if (Options.EnableGpuHitTesting && !_suspendHitTestCacheWrites)
        {
            _hitTestCacheBuilder.PushClip(clipBounds, transform);
        }
    }

    private void PopHitTestClip()
    {
        if (Options.EnableGpuHitTesting && !_suspendHitTestCacheWrites)
        {
            _hitTestCacheBuilder.PopClip();
        }
    }

    private void AddHitTestStateCommand(RenderCommand command, Matrix4x4 transform)
    {
        if (!Options.EnableGpuHitTesting ||
            _suspendHitTestCacheWrites ||
            !IsHitTestStateCommand(command.Type))
        {
            return;
        }

        // The compositor has already folded CameraView and the enclosing
        // visual/picture transform into the hit-test transform. Clear only the
        // late-render routing marker so the cache builder accepts the resolved
        // command without attempting to interpret GPU state a second time.
        command.UseGpuTransforms = false;
        command.CameraView = default;
        _hitTestCacheBuilder.AddCommand(command, transform);
    }

    private void AddHitTestDrawCommand(RenderCommand command, Matrix4x4 transform)
    {
        if (!Options.EnableGpuHitTesting ||
            _suspendHitTestCacheWrites ||
            IsHitTestStateCommand(command.Type))
        {
            return;
        }

        command.UseGpuTransforms = false;
        command.CameraView = default;
        _hitTestCacheBuilder.AddCommand(command, transform);
    }

    private void AddHitTestDrawCommand(RenderCommand command, Matrix4x4 transform, IRenderDataProvider provider)
    {
        if (!Options.EnableGpuHitTesting ||
            _suspendHitTestCacheWrites ||
            IsHitTestStateCommand(command.Type))
        {
            return;
        }

        command.UseGpuTransforms = false;
        command.CameraView = default;
        _hitTestCacheBuilder.AddCommand(command, transform, provider);
    }

    private static bool IsHitTestStateCommand(RenderCommandType type)
    {
        return type is
            RenderCommandType.PushClip or
            RenderCommandType.PopClip or
            RenderCommandType.PushGeometryClip or
            RenderCommandType.PopGeometryClip or
            RenderCommandType.PushOpacity or
            RenderCommandType.PopOpacity or
            RenderCommandType.PushOpacityMask or
            RenderCommandType.PopOpacityMask;
    }

    private void EnsurePathHitTestCompilation(PathGeometry path)
    {
        try
        {
            _pathAtlas.TryGetCompiledHitTestPath(
                path,
                out _,
                out _,
                out _,
                out _,
                out _,
                out _);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private readonly List<ICompositorExtension> _registeredExtensions = new();
    private readonly Dictionary<int, ICompositorExtension> _extensionsById = new();
    private readonly List<PreparedExtensionDrawCallRestore>
        _preparedExtensionDrawCallRestores = new();
    private int _extensionFrameDepth;

    private readonly record struct PreparedExtensionDrawCallRestore(
        List<CompositorDrawCall> DrawCalls,
        int Index,
        CompositorDrawCall Original);

    public void RegisterExtension(int id, ICompositorExtension extension)
    {
        lock (_registeredExtensions)
        {
            _registeredExtensions.Add(extension);
            _extensionsById[id] = extension;
            _compiledSceneReusable = false;
        }
    }

    public ICompositorExtension? GetExtension(int id)
    {
        lock (_registeredExtensions)
        {
            return _extensionsById.TryGetValue(id, out var ext) ? ext : null;
        }
    }

    private bool BeginExtensionFrame()
    {
        bool ownsFrame = _extensionFrameDepth++ == 0;
        if (!ownsFrame)
        {
            return false;
        }

        try
        {
            lock (_registeredExtensions)
            {
                var extensionCount = _registeredExtensions.Count;
                for (var extensionIndex = 0; extensionIndex < extensionCount; extensionIndex++)
                {
                    var ext = _registeredExtensions[extensionIndex];
                    ext.BeginFrame(this);
                }
            }

            return true;
        }
        catch
        {
            _extensionFrameDepth--;
            throw;
        }
    }

    private void EndExtensionFrame(bool ownsFrame)
    {
        try
        {
            if (ownsFrame)
            {
                lock (_registeredExtensions)
                {
                    var extensionCount = _registeredExtensions.Count;
                    for (var extensionIndex = 0; extensionIndex < extensionCount; extensionIndex++)
                    {
                        var ext = _registeredExtensions[extensionIndex];
                        ext.EndFrame(this);
                    }
                }
            }
        }
        finally
        {
            _extensionFrameDepth--;
        }
    }

    private int PrepareExtensionDrawCalls(bool isOffscreen)
    {
        int restoreStart = _preparedExtensionDrawCallRestores.Count;
        try
        {
            Span<CompositorDrawCall> drawCalls =
                CollectionsMarshal.AsSpan(_drawCalls);
            for (int index = 0; index < drawCalls.Length; index++)
            {
                CompositorDrawCall original = drawCalls[index];
                if (original.Type != DrawCallType.Extension)
                {
                    continue;
                }

                ICompositorExtension? extension =
                    GetExtension(original.ExtensionId);
                if (extension == null ||
                    !extension.TryPrepareDrawCall(
                        this,
                        isOffscreen,
                        in original,
                        out CompositorDrawCall prepared))
                {
                    continue;
                }

                _preparedExtensionDrawCallRestores.Add(
                    new PreparedExtensionDrawCallRestore(
                        _drawCalls,
                        index,
                        original));
                drawCalls[index] = prepared;
            }

            return restoreStart;
        }
        catch
        {
            RestorePreparedExtensionDrawCalls(restoreStart);
            throw;
        }
    }

    private void RestorePreparedExtensionDrawCalls(int restoreStart)
    {
        if (restoreStart < 0 ||
            restoreStart > _preparedExtensionDrawCallRestores.Count)
        {
            return;
        }

        for (int index =
                 _preparedExtensionDrawCallRestores.Count - 1;
             index >= restoreStart;
             index--)
        {
            PreparedExtensionDrawCallRestore restore =
                _preparedExtensionDrawCallRestores[index];
            restore.DrawCalls[restore.Index] = restore.Original;
        }

        int restoreCount =
            _preparedExtensionDrawCallRestores.Count -
            restoreStart;
        if (restoreCount > 0)
        {
            _preparedExtensionDrawCallRestores.RemoveRange(
                restoreStart,
                restoreCount);
        }
    }

    // Decoupled hooks to remove hard dependency on UI layer
    public event Action<uint, uint>? PreRender;
    public Func<System.Collections.Generic.IReadOnlyList<Visual>>? GetExternalLayers { get; set; }
    public Func<Visual?>? GetTooltip { get; set; }
    public Func<Vector2>? GetMousePosition { get; set; }
    public Action<DrawingContext, uint, uint>? RenderDiagnostics { get; set; }
    public Func<bool>? HasDynamicDiagnostics { get; set; }
    public Vector4 ClearColor { get; set; } = new Vector4(0.08f, 0.08f, 0.12f, 1.0f);

    /// <summary>
    /// When true (with single-sampled primary target), the primary render pass preserves existing
    /// target contents (<c>LoadOp.Load</c>) instead of clearing, matching native <c>PRESERVE_TARGET</c>.
    /// </summary>
    public bool PreserveTarget { get; set; }

    /// <summary>
    /// Optional logical-coordinate damage rectangle applied to the primary render pass scissor and
    /// O(1) draw-call culling, matching native <c>DAMAGE_RECT</c>.
    /// </summary>
    public Rect? DamageRect { get; set; }

    /// <summary>
    /// When true alongside <see cref="DamageRect"/>, indicates the visual tree was already
    /// pre-culled to the active horizontal band; exact hardware band scissors still apply.
    /// </summary>
    public bool BandPreculled { get; set; }

    public unsafe BindGroupLayout* VectorUniformBindGroupLayout => _vectorUniformBindGroupLayout;
    public unsafe BindGroupLayout* VectorUniformBindGroupLayoutOffscreen => _vectorUniformBindGroupLayoutOffscreen;
    internal unsafe BindGroupLayout* MaskBindGroupLayout => _maskBindGroupLayout;
    internal unsafe BindGroupLayout* MaskBindGroupLayoutOffscreen => _maskBindGroupLayoutOffscreen;

    private readonly WgpuContext _context;
    private readonly WgpuDeviceIdentity _deviceIdentity;
    private readonly GpuImageSamplingPath _imageSamplingPath;
    private readonly RenderPipelineCache _pipelineCache;
    private readonly GlyphAtlas _atlas;
    private readonly PathAtlas _pathAtlas;
    private WgpuBindGroupLayoutLease _vectorUniformBindGroupLayoutLease = null!;
    private WgpuBindGroupLayoutLease _textUniformBindGroupLayoutLease = null!;
    private WgpuBindGroupLayoutLease _textureUniformBindGroupLayoutLease = null!;
    private WgpuBindGroupLayoutLease _pathAtlasBindGroupLayoutLease = null!;
    private WgpuBindGroupLayoutLease _atlasBindGroupLayoutLease = null!;
    private WgpuBindGroupLayoutLease _textureBindGroupLayoutLease = null!;
    private WgpuBindGroupLayoutLease _maskBindGroupLayoutLease = null!;
    private WgpuBindGroupLayoutLease _retainedGlyphBindGroupLayoutLease = null!;
    private WgpuPipelineLayoutLease _vectorPipelineLayoutLease = null!;
    private WgpuPipelineLayoutLease _textPipelineLayoutLease = null!;
    private WgpuPipelineLayoutLease _texturePipelineLayoutLease = null!;
    private WgpuPipelineLayoutLease _retainedGlyphPipelineLayoutLease = null!;
    private BindGroupLayout* _pathAtlasBindGroupLayout;
    private BindGroup* _pathAtlasBindGroup;
    private BindGroupLayout* _pathAtlasBindGroupLayoutOffscreen;
    private BindGroup* _pathAtlasBindGroupOffscreen;
    private ulong _boundGlyphAtlasTextureRevision;
    private ulong _boundPathAtlasTextureRevision;

    // MSAA color target resources
    private Texture* _msaaTexture;
    private TextureView* _msaaTextureView;
    private uint _msaaWidth;
    private uint _msaaHeight;
    private GpuTexture? _advancedBlendScratchTexture;
    private GpuTexture? _advancedBlendSourceTexture;
    private GpuTexture? _rasterPresentationTexture;
    private BindGroupLayout* _advancedBlendBindGroupLayout;
    private PipelineLayout* _advancedBlendPipelineLayout;
    private RenderPipeline* _advancedBlendPipeline;
    private readonly List<AdvancedBlendPassResource> _advancedBlendPassResources = new();
    private int _advancedBlendPassResourceCount;
    private uint _advancedBlendSourceUnderutilizedFrames;
    private ulong _advancedBlendLastUsedFrame;
    private ulong _rasterPresentationLastUsedFrame;
    private const uint AdvancedBlendShrinkDelayFrames = 240;

    // Uniform buffer (Projection Matrix)
    private readonly GpuBuffer _uniformBuffer;
    private BindGroup* _vectorUniformBindGroup;
    private BindGroup* _textUniformBindGroup;
    private BindGroup* _textureUniformBindGroup;
    private BindGroupLayout* _vectorUniformBindGroupLayout;
    private BindGroupLayout* _textUniformBindGroupLayout;
    private BindGroupLayout* _textureUniformBindGroupLayout;

    private BindGroup* _vectorUniformBindGroupOffscreen;
    private BindGroup* _textUniformBindGroupOffscreen;
    private BindGroup* _textureUniformBindGroupOffscreen;
    private BindGroupLayout* _vectorUniformBindGroupLayoutOffscreen;
    private BindGroupLayout* _textUniformBindGroupLayoutOffscreen;
    private BindGroupLayout* _textureUniformBindGroupLayoutOffscreen;
    private bool _useGpuTransformsActive;
    private Matrix4x4 _cameraViewMatrix;
    private bool _hasGpuTransformsInFrame;
    private Matrix4x4 _gpuTransformsCameraView;
    private uint? _explicitRenderTargetWidth;
    private uint? _explicitRenderTargetHeight;
    private RenderTargetViewport? _explicitRenderTargetViewport;
    private float? _explicitDpiScale;

    // Sampler & Texture Bind Group for Typography
    private Sampler* _atlasSampler;
    private Sampler* _nearestTextureSampler;
    private Sampler* _mipmapTextureSampler;
    private readonly Dictionary<byte, nint> _anisotropicTextureSamplers = new();
    private readonly Dictionary<TextureSamplingMode, nint>
        _filteredTextureSamplers = new();
    private readonly Dictionary<TextureSamplerKey, nint>
        _addressedTextureSamplers = new();
    private BindGroup* _atlasBindGroup;
    private BindGroupLayout* _atlasBindGroupLayout;
    private BindGroup* _atlasBindGroupOffscreen;
    private BindGroupLayout* _atlasBindGroupLayoutOffscreen;

    // Render Pipelines
    private RenderPipeline* _vectorPipeline;
    private RenderPipeline* _solidRectPipeline;
    private RenderPipeline* _solidRoundedPipeline;
    private RenderPipeline* _textPipeline;
    private RenderPipeline* _texturePipeline;
    private RenderPipeline* _vectorPipelineOffscreen;
    private RenderPipeline* _solidRectPipelineOffscreen;
    private RenderPipeline* _solidRoundedPipelineOffscreen;
    private RenderPipeline* _textPipelineOffscreen;
    private RenderPipeline* _texturePipelineOffscreen;
    private readonly Dictionary<PipelineSelectionKey, nint> _selectedPipelines = new();
    private readonly Dictionary<RoundedRectanglePathKey, PathGeometry> _roundedRectanglePaths = new();
    private BindGroupLayout* _textureBindGroupLayout;
    private BindGroupLayout* _textureBindGroupLayoutOffscreen;

    private readonly record struct PipelineSelectionKey(
        DrawCallType Type,
        byte VectorKind,
        GpuBlendMode BlendMode,
        bool IsOffscreen,
        TextureFormat? OverrideFormat,
        GpuTextureAlphaMode TextureAlphaMode,
        bool HasMask);

    private readonly record struct RoundedRectanglePathKey(
        float X,
        float Y,
        float Width,
        float Height,
        float RadiusX,
        float RadiusY);

    private const int MaximumRoundedRectanglePathCacheEntries = 256;
    private static readonly SolidColorBrush GeometryMaskCoverageBrush =
        new(Vector4.One);

    // High performance Chart GPGPU pipelines
    private RenderPipeline* _chartLinePipeline;
    private RenderPipeline* _chartScatterPipeline;
    private RenderPipeline* _chartLinePipelineOffscreen;
    private RenderPipeline* _chartScatterPipelineOffscreen;
    private BindGroupLayout* _chartLineBindGroupLayout;
    private BindGroupLayout* _chartScatterBindGroupLayout;

    // Captured frame parameters
    private uint _currentWidth;
    private uint _currentHeight;
    private float _currentDpiScale;
    private Matrix4x4 _currentProjection;


    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, GpuSeriesBuffer> _dynamicGpuBufferCache = new();
    private readonly ConditionalWeakTable<Visual, RetainedVisualCommands> _retainedVisualCommands = new();

    // Batch buffers (Dynamic GPU vertex & index buffers)
    private GpuBuffer _vectorVertexBuffer;
    private GpuBuffer _vectorIndexBuffer;
    private GpuBuffer _textVertexBuffer;
    private GpuBuffer _textureVertexBuffer;
    private GpuBuffer _textureIndexBuffer;

    // Masking & Blending state
    private readonly List<GpuTexture> _maskTexturePool = new();
    private readonly int[] _recentMaskTextureDemand = new int[8];
    private int _recentMaskTextureDemandIndex;
    private int _recentMaskTextureDemandCount;
    private int _maskTextureRetentionLimit = 8;
    private int _peakMaskTextureDemand;
    private int _currentFrameAffineRectangleMaskDemand;
    private int _currentFrameRoundedGeometryMaskDemand;
    private int _currentFrameNonAxisAlignedCanonicalGeometryMaskDemand;
    private int _currentFrameGeneralGeometryMaskDemand;
    private int _currentFrameOpacityMaskDemand;
    private bool _incrementalPagesBlockedByAnalyticMask;
    private int _peakAffineRectangleMaskDemand;
    private int _peakRoundedGeometryMaskDemand;
    private int _peakNonAxisAlignedCanonicalGeometryMaskDemand;
    private int _peakGeneralGeometryMaskDemand;
    private int _peakOpacityMaskDemand;
    private float _minimumCanonicalGeometryMaskOffAxis = float.PositiveInfinity;
    private float _maximumCanonicalGeometryMaskOffAxis;
    private SmallValueStack<MaskTextureState> _maskStack;
    private readonly Dictionary<GpuTexture, MaskBindGroupResource> _maskBindGroups = new();
    private readonly List<MaskBindGroupResource> _analyticMaskResourcePool = new();
    private readonly List<MaskBindGroupResource> _analyticMasksToReturnToPool = new();
    private readonly List<MaskBindGroupResource> _compiledSceneAnalyticMaskResources = new();
    private readonly Dictionary<GpuTexture, MaskRenderResource> _maskRenderResources = new();
    private readonly Dictionary<GpuTexture, MaskPixelBounds> _maskTextureBounds = new();

    private PipelineLayout* _vectorPipelineLayout;
    private PipelineLayout* _textPipelineLayout;
    private PipelineLayout* _texturePipelineLayout;
    private PipelineLayout* _vectorPipelineLayoutOffscreen;
    private PipelineLayout* _textPipelineLayoutOffscreen;
    private PipelineLayout* _texturePipelineLayoutOffscreen;
    private BindGroupLayout* _retainedGlyphBindGroupLayout;
    private PipelineLayout* _retainedGlyphPipelineLayout;
    private PipelineLayout* _retainedGlyphPipelineLayoutOffscreen;
    private ShaderModule* _retainedGlyphShaderModule;

    private GpuTexture? _dummyMaskTexture;
    private GpuBuffer? _dummyMaskSamplingBuffer;
    private BindGroup* _dummyMaskBindGroup;
    private BindGroup* _dummyMaskBindGroupOffscreen;

    private BindGroupLayout* _maskBindGroupLayout;
    private BindGroupLayout* _maskBindGroupLayoutOffscreen;

    private static class BaseDeviceResourceKeys
    {
        private const string Scope = "ProGPU.Scene.Compositor.Base";

        public static readonly WgpuDeviceResourceKey VectorUniform =
            new(Scope, "VectorUniform");
        public static readonly WgpuDeviceResourceKey UniformOnly =
            new(Scope, "UniformOnly");
        public static readonly WgpuDeviceResourceKey SamplerTexture =
            new(Scope, "SamplerTexture");
        public static readonly WgpuDeviceResourceKey MaskSamplerTexture =
            new(Scope, "MaskSamplerTexture");
        public static readonly WgpuDeviceResourceKey TextAtlas =
            new(Scope, "TextAtlas");
        public static readonly WgpuDeviceResourceKey RetainedGlyph =
            new(Scope, "RetainedGlyph");
        public static readonly WgpuDeviceResourceKey VectorPipeline =
            new(Scope, "VectorPipeline");
        public static readonly WgpuDeviceResourceKey TextPipeline =
            new(Scope, "TextPipeline");
        public static readonly WgpuDeviceResourceKey TexturePipeline =
            new(Scope, "TexturePipeline");
        public static readonly WgpuDeviceResourceKey RetainedGlyphPipeline =
            new(Scope, "RetainedGlyphPipeline");
    }

    private SmallValueStack<GpuBlendMode> _blendModeStack;
    private GpuBlendMode _activeBlendMode = GpuBlendMode.SrcOver;

    private readonly List<MaskRenderPassInfo> _maskRenderPasses = new();
    private readonly List<GpuTexture> _masksToReturnToPool = new();
    private int _lastMaskRenderPassCount;
    private int _lastMaskRenderDrawCallCount;
    private ulong _lastMaskCopyBytes;
    private SmallValueStack<List<CompositorDrawCall>> _drawCallListPool;
    private const int MaxPooledDrawCallLists = 64;
    private const int MaxPooledDrawCallListCapacity = 4096;

    public enum DrawCallType
    {
        Vector,
        Texture,
        Text,
        StaticDxf,
        ChartLine,
        ChartScatter,
        Extension,
        HintedGlyphPaint
    }

    public struct CompositorDrawCall
    {
        public DrawCallType Type;
        public bool IsSolidRect;
        public bool IsSolidRounded;
        public uint IndexStart;
        public uint IndexCount;
        public GpuTexture? Texture;
        public object? StaticBuffer;

        // GPU Chart properties
        public Matrix4x4 Transform;
        public float LineThicknessOrRadius;
        public Vector4 Color;
        public Vector2 Scale;
        public Vector2 Translate;
        public Rect? ClipRect;
        public GpuTexture? MaskTexture;
        public nint MaskBindGroupOverride;
        public GpuBlendMode BlendMode;
        public TextureSamplingMode TextureSamplingMode;
        public byte TextureMaxAnisotropy;
        public TextureAddressMode TextureAddressModeU;
        public TextureAddressMode TextureAddressModeV;
        public GpuTextureAlphaMode TextureAlphaMode;
        public GpuRasterOperation RasterOperation;
        public bool HasImageEffect;
        public ImageEffectCommandData ImageEffect;

        // Custom Extension properties
        public int ExtensionId;
        public int IntParam;
        public float FloatParam;
        public object? DataParam;
        public int PointBufferOffset;
        public int PointBufferCount;
        public int DoubleBufferOffset;
        public int DoubleBufferCount;
        public int WeightBufferOffset;
        public int WeightBufferCount;
        public int FloatBufferOffset;
        public int FloatBufferCount;
        public Brush? Brush;
        public Pen? Pen;
        public PathGeometry? Path;
    }

    private readonly List<VectorVertex> _vectorVerticesList = new();
    private readonly List<uint> _vectorIndicesList = new();
    private readonly List<GlyphInstance> _textVerticesList = new();
    private static readonly ulong GlyphInstanceStride = (ulong)Unsafe.SizeOf<GlyphInstance>();
    private readonly List<VectorVertex> _textureVerticesList = new();
    private readonly List<uint> _textureIndicesList = new();
    public readonly struct TextureCacheKey : IEquatable<TextureCacheKey>
    {
        public readonly ulong TextureId;
        public readonly uint Generation;
        public readonly bool IsOffscreen;
        public readonly TextureSamplingMode SamplingMode;
        public readonly byte MaxAnisotropy;
        public readonly TextureAddressMode AddressModeU;
        public readonly TextureAddressMode AddressModeV;

        public TextureCacheKey(
            ulong textureId,
            uint generation,
            bool isOffscreen,
            TextureSamplingMode samplingMode,
            byte maxAnisotropy,
            TextureAddressMode addressModeU = TextureAddressMode.Clamp,
            TextureAddressMode addressModeV = TextureAddressMode.Clamp)
        {
            TextureId = textureId;
            Generation = generation;
            IsOffscreen = isOffscreen;
            SamplingMode = samplingMode;
            MaxAnisotropy = samplingMode == TextureSamplingMode.LinearMipmap && maxAnisotropy > 1
                ? (byte)Math.Clamp((int)maxAnisotropy, 2, 16)
                : (byte)1;
            AddressModeU = addressModeU;
            AddressModeV = addressModeV;
        }

        public bool Equals(TextureCacheKey other) =>
            TextureId == other.TextureId &&
            Generation == other.Generation &&
            IsOffscreen == other.IsOffscreen &&
            SamplingMode == other.SamplingMode &&
            MaxAnisotropy == other.MaxAnisotropy &&
            AddressModeU == other.AddressModeU &&
            AddressModeV == other.AddressModeV;
        public override bool Equals(object? obj) => obj is TextureCacheKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(
            TextureId,
            Generation,
            IsOffscreen,
            SamplingMode,
            MaxAnisotropy,
            AddressModeU,
            AddressModeV);
    }

    public class CachedBindGroup
    {
        public nint BindGroupPtr { get; }
        public ulong LastUsedFrame { get; set; }

        public CachedBindGroup(nint bindGroupPtr, ulong lastUsedFrame)
        {
            BindGroupPtr = bindGroupPtr;
            LastUsedFrame = lastUsedFrame;
        }
    }

    private sealed class AdvancedBlendPassResource
    {
        public required GpuBuffer UniformBuffer { get; init; }
        public nint TextureUniformBindGroupPtr { get; init; }
        public nint HintedGlyphPaintUniformBindGroupPtr { get; set; }
        public GpuTexture? RasterPatternTexture { get; set; }
    }

    private readonly List<CompositorDrawCall> _drawCalls = new();
    private readonly List<RetainedResourceLease>
        _frameRetainedResources = new();
    private readonly List<RetainedResourceLease>
        _compiledSceneRetainedResources = new();
    private readonly List<CompiledVisualVersion> _compiledExternalLayers = new();
    private readonly List<CompiledLayerVersion> _compiledLayerOwners = new();
    private readonly List<CompiledEffectVersion> _compiledEffectOwners = new();
    private readonly Dictionary<TextureCacheKey, CachedBindGroup> _persistentTextureBindGroups = new();
    private readonly List<GpuBrush> _activeBrushes = new();
    private Dictionary<int, int>? _activeBrushHead = new();
    private List<int>? _activeBrushNext = new();
    private readonly List<GpuTextStyle> _activeTextStyles = new();
    private int _legacyTextVertexCount;
    private readonly List<GpuGradientStop> _activeGradientStops = new();
    private readonly Dictionary<int, GpuGradientStop[]> _perlinNoiseTableCache = new();
    private GpuBuffer _brushesStorageBuffer;
    private GpuBuffer _textStylesStorageBuffer;
    private GpuBuffer _gradientStopsStorageBuffer;
    private ulong _frameNumber = 0;
    private bool _compiledSceneReusable;
    private RenderBundle* _compiledRenderBundle;
    private int _compiledRenderBundleDrawCallCount;
    private string _compiledSceneCacheStateReason = "No compiled scene";
    private string? _currentSceneCacheMissReason;
    private Visual? _compiledSceneRoot;
    private long _compiledSceneRootVersion;
    private uint _compiledSceneWidth;
    private uint _compiledSceneHeight;
    private uint? _compiledSceneRenderTargetWidth;
    private uint? _compiledSceneRenderTargetHeight;
    private uint _compiledScenePhysicalWidth;
    private uint _compiledScenePhysicalHeight;
    private RenderTargetViewport? _compiledSceneRenderTargetViewport;
    private float _compiledSceneDpiScale;
    private Visual? _compiledSceneToolTip;
    private long _compiledSceneToolTipVersion;
    private ulong _compiledSceneGlyphAtlasGeneration;
    private ulong _compiledScenePathAtlasGeneration;
    private bool _compiledSceneHasGpuTransforms;
    private Matrix4x4 _compiledSceneGpuTransformsCameraView;
    private bool _compiledSceneContainsDrawingVisual;
    private readonly List<CompiledVisualVersion> _compiledEmbeddedVisuals = new();
    private readonly List<CompiledVisualVersion> _embeddedVisualsInFrame = new();
    private readonly Action<Visual> _sourceHitTestEmbeddedVisualObserver;
    private readonly HashSet<Visual> _embeddedVisualsBeingCompiled = new();
    private readonly object _offscreenRenderLock = new();
    private int _offscreenRenderDepth;
    private int _visualCompilationDepth;
    private float _totalTime = 0f;
    private readonly Dictionary<TextLayoutCacheKey, TextLayoutCacheEntry> _layoutCache = new();
    private readonly Queue<TextLayoutCacheUse> _layoutCacheUses = new();
    private readonly Stack<TextLayout> _textLayoutPool = new();
    private int _cachedTextLayoutGlyphCount;
    private long _textLayoutCacheCompilationGeneration;
    private readonly Dictionary<VectorGlyphPathCacheKey, PathGeometry> _vectorGlyphPathCache = new();
    private enum BatchType
    {
        None,
        Vector,
        SolidRect,
        SolidRounded,
        Text
    }

    private const int SolidRoundedSpecializationThreshold = 32;
    private int _previousSolidRoundedPrimitiveCount;
    private int _currentSolidRoundedPrimitiveCount;

    private readonly record struct CompiledVisualVersion(Visual Visual, long ChangeVersion);
    private readonly record struct CompiledLayerVersion(Visual Visual, GpuTexture Texture);
    private readonly record struct CompiledEffectVersion(
        Visual Visual,
        EffectBase Effect,
        int CacheKey,
        EffectTextureSet Textures);
    private readonly record struct TextLayoutCacheKey(
        string Text,
        TtfFont Font,
        float Size,
        float MaxWidth,
        TextAlignment Alignment,
        TextShapingOptions? Shaping);

    private readonly record struct TextLayoutCacheEntry(
        TextLayout Layout,
        int GlyphCount,
        long LastUsedGeneration);

    private readonly record struct TextLayoutCacheUse(
        TextLayoutCacheKey Key,
        long Generation);

    [Flags]
    private enum VisualCompositeScope
    {
        None = 0,
        Clip = 1,
        OuterClip = 2,
        Opacity = 4,
        OpacityMask = 8,
        GeometryClip = 16,
        OuterClipChain = 32,
        LocalCompositeClip = 64
    }

    private BatchType _currentBatchType = BatchType.None;
    private uint _pendingVectorStart = 0;
    private uint _pendingTextStart = 0;

    private readonly ComputeAccelerator _compute;
    private readonly Dictionary<Visual, EffectTextureSet> _effectTextures = new();
    private readonly Dictionary<Visual, int> _effectCacheKeys = new();
    private readonly Dictionary<Visual, WpfShaderEffectParams> _wpfShaderEffectDrawParams = new();
    private readonly HashSet<Visual> _elementsRenderingEffects = new();
    private readonly HashSet<Visual> _elementsRenderingLayers = new();
    private readonly Dictionary<Visual, GpuTexture> _allocatedLayerTextures = new();
    private readonly HashSet<Visual> _activeLayerTextureOwners = new();

    private sealed class EffectTextureSet : IDisposable
    {
        public EffectTextureSet(GpuTexture source)
        {
            Source = source;
        }

        public GpuTexture Source { get; }

        public bool? SuppressesClearType { get; set; }

        public EffectCaptureFrame? CaptureFrame { get; set; }

        public GpuTexture? Temporary { get; private set; }

        public GpuTexture? Destination { get; private set; }

        public GpuTexture? MaskSource { get; private set; }

        public void EnsureSize(uint width, uint height)
        {
            Source.Resize(width, height);
            Destination?.Resize(width, height);
            MaskSource?.Resize(width, height);
        }

        public GpuTexture EnsureTemporary(
            WgpuContext context,
            uint width,
            uint height,
            TextureFormat format,
            TextureUsage usage = TextureUsage.TextureBinding | TextureUsage.StorageBinding)
        {
            if (Temporary != null && (Temporary.Format != format || Temporary.Usage != usage))
            {
                Temporary.Dispose();
                Temporary = null;
            }

            Temporary ??= new GpuTexture(
                context,
                width,
                height,
                format,
                usage,
                format == TextureFormat.R8Unorm
                    ? "Effect Alpha Temporary"
                    : "Effect Color Temporary",
                alphaMode: GpuTextureAlphaMode.Premultiplied);
            Temporary.Resize(width, height);
            return Temporary;
        }

        public GpuTexture EnsureDestination(
            WgpuContext context,
            uint width,
            uint height,
            TextureFormat format = TextureFormat.Rgba8Unorm,
            TextureUsage usage = TextureUsage.TextureBinding | TextureUsage.StorageBinding)
        {
            if (Destination != null && (Destination.Format != format || Destination.Usage != usage))
            {
                Destination.Dispose();
                Destination = null;
            }

            Destination ??= new GpuTexture(
                context,
                width,
                height,
                format,
                usage,
                "Effect Destination",
                alphaMode: GpuTextureAlphaMode.Premultiplied);
            Destination.Resize(width, height);
            return Destination;
        }

        public GpuTexture EnsureMaskSource(
            WgpuContext context,
            uint width,
            uint height,
            TextureFormat format = TextureFormat.Rgba8Unorm)
        {
            if (MaskSource != null && MaskSource.Format != format)
            {
                MaskSource.Dispose();
                MaskSource = null;
            }

            MaskSource ??= new GpuTexture(
                context,
                width,
                height,
                format,
                TextureUsage.RenderAttachment |
                TextureUsage.TextureBinding,
                "Effect Mask Source",
                alphaMode: GpuTextureAlphaMode.Premultiplied);
            MaskSource.Resize(width, height);
            return MaskSource;
        }

        public void ReleaseTemporary()
        {
            Temporary?.Dispose();
            Temporary = null;
        }

        public void ReleaseDestination()
        {
            Destination?.Dispose();
            Destination = null;
        }

        public void ReleaseMaskSource()
        {
            MaskSource?.Dispose();
            MaskSource = null;
        }

        public void Dispose()
        {
            Source.Dispose();
            Temporary?.Dispose();
            Destination?.Dispose();
            MaskSource?.Dispose();
            Temporary = null;
            Destination = null;
            MaskSource = null;
        }
    }

    private bool _isDisposed;
    public bool IsDisposed => _isDisposed;

    private SmallValueStack<Rect> _clipStack;
    private SmallValueStack<bool> _clipScopeIsGeometryMask;
    private Rect? _activeClipRect;

    private SmallValueStack<float> _opacityStack;
    private float _activeOpacity = 1.0f;

    public static float DefaultTextGamma = 1.43f;
    public static float DefaultTextContrast = 1.15f;
    public static bool IsCacheAsLayerEnabled { get; set; } = true;

    private static bool UsesLayerCache(Visual visual) =>
        visual.CacheAsLayer && (IsCacheAsLayerEnabled || visual.RequiresLayerCache);

    private bool _suppressCachedClearType;

    internal static TextRenderingMode ResolveCachedTextRenderingMode(TextRenderingMode mode, bool suppressClearType) =>
        suppressClearType && mode == TextRenderingMode.ClearType ? TextRenderingMode.Grayscale : mode;

    public int VectorVertexCount => _vectorVerticesList.Count;
    public List<VectorVertex> VectorVertices => _vectorVerticesList;
    public List<uint> VectorIndices => _vectorIndicesList;
    public int CachedTextLayoutCount => _layoutCache.Count;
    public int CachedTextLayoutGlyphCount => _cachedTextLayoutGlyphCount;

    public WgpuContext Context => _context;
    internal RenderPipelineCache PipelineCache => _pipelineCache;
    internal GpuBuffer VectorVertexBuffer => _vectorVertexBuffer;
    internal GpuBuffer VectorIndexBuffer => _vectorIndexBuffer;
    internal GpuBuffer VectorUniformBuffer => _uniformBuffer;
    internal GpuBuffer BrushesStorageBuffer => _brushesStorageBuffer;
    internal GpuBuffer TextStylesStorageBuffer => _textStylesStorageBuffer;
    internal GpuBuffer GradientStopsStorageBuffer => _gradientStopsStorageBuffer;
    internal uint CurrentWidth => _currentWidth;
    internal uint CurrentHeight => _currentHeight;
    internal float CurrentCanvasPixelX => _explicitRenderTargetViewport.HasValue
        ? _explicitRenderTargetViewport.Value.X
        : 0f;

    internal float CurrentCanvasPixelY => _explicitRenderTargetViewport.HasValue
        ? _explicitRenderTargetViewport.Value.Y
        : 0f;

    internal float CurrentCanvasPixelWidth => _explicitRenderTargetViewport.HasValue
        ? _explicitRenderTargetViewport.Value.Width
        : _explicitRenderTargetWidth.HasValue
        ? _explicitRenderTargetWidth.Value
        : MathF.Max(1f, _currentWidth * (_currentDpiScale > 0f ? _currentDpiScale : 1f));

    internal float CurrentCanvasPixelHeight => _explicitRenderTargetViewport.HasValue
        ? _explicitRenderTargetViewport.Value.Height
        : _explicitRenderTargetHeight.HasValue
        ? _explicitRenderTargetHeight.Value
        : MathF.Max(1f, _currentHeight * (_currentDpiScale > 0f ? _currentDpiScale : 1f));
    private uint CurrentCanvasPixelXUInt => RoundNonNegativeToUInt(CurrentCanvasPixelX);
    private uint CurrentCanvasPixelYUInt => RoundNonNegativeToUInt(CurrentCanvasPixelY);
    private uint CurrentCanvasPixelWidthUInt => Math.Max(1u, RoundNonNegativeToUInt(CurrentCanvasPixelWidth));
    private uint CurrentCanvasPixelHeightUInt => Math.Max(1u, RoundNonNegativeToUInt(CurrentCanvasPixelHeight));
    private uint CurrentMaskTargetPixelWidthUInt => _explicitRenderTargetViewport.HasValue && _explicitRenderTargetWidth.HasValue
        ? Math.Max(1u, _explicitRenderTargetWidth.Value)
        : CurrentCanvasPixelWidthUInt;

    private uint CurrentMaskTargetPixelHeightUInt => _explicitRenderTargetViewport.HasValue && _explicitRenderTargetHeight.HasValue
        ? Math.Max(1u, _explicitRenderTargetHeight.Value)
        : CurrentCanvasPixelHeightUInt;
    public float CurrentDpiScale => _currentDpiScale;
    /// <summary>Current logical-coordinate projection during extension compile/prepare/render callbacks, including offscreen targets.</summary>
    public Matrix4x4 CurrentProjection => _currentProjection;
    internal System.Runtime.CompilerServices.ConditionalWeakTable<object, GpuSeriesBuffer> DynamicGpuBufferCache => _dynamicGpuBufferCache;
    internal List<CompositorDrawCall> DrawCalls => _drawCalls;
    internal Rect? ActiveClipRect => _activeClipRect;
    /// <summary>Accumulated source opacity during an extension's Compile callback. Capture with its retained draw data.</summary>
    public float ActiveOpacity => _activeOpacity;
    internal uint PendingVectorStart { get => _pendingVectorStart; set => _pendingVectorStart = value; }
    internal uint PendingTextStart { get => _pendingTextStart; set => _pendingTextStart = value; }
    internal BindGroup* VectorUniformBindGroup => _vectorUniformBindGroup;
    internal BindGroup* VectorUniformBindGroupOffscreen => _vectorUniformBindGroupOffscreen;
    internal Sampler* AtlasSampler => _atlasSampler;
    internal ulong FrameNumber => _frameNumber;

    internal void CompilePolyline(IRenderDataProvider? provider, RenderCommand cmd, in Matrix4x4 transform) => CompilePolylineCommand(provider, cmd, transform);

    internal void CompileSpline(IRenderDataProvider? provider, RenderCommand cmd, in Matrix4x4 transform)
    {
        if (!IsRenderableStroke(cmd.Pen))
        {
            return;
        }

        ReadOnlySpan<Vector2> controlPoints =
            cmd.PolylinePoints is { Length: > 0 } inlinePoints
                ? inlinePoints
                : provider != null && cmd.PointBufferCount > 0
                    ? provider.GetPoints(cmd.PointBufferOffset, cmd.PointBufferCount)
                    : ReadOnlySpan<Vector2>.Empty;
        ReadOnlySpan<double> knots =
            cmd.SplineKnots is { Length: > 0 } inlineKnots
                ? inlineKnots
                : provider != null && cmd.DoubleBufferCount > 0
                    ? provider.GetDoubles(cmd.DoubleBufferOffset, cmd.DoubleBufferCount)
                    : ReadOnlySpan<double>.Empty;
        ReadOnlySpan<double> weights =
            cmd.SplineWeights is { Length: > 0 } inlineWeights
                ? inlineWeights
                : provider != null && cmd.WeightBufferCount > 0
                    ? provider.GetDoubles(cmd.WeightBufferOffset, cmd.WeightBufferCount)
                    : ReadOnlySpan<double>.Empty;

        if (controlPoints.Length < 2 || knots.IsEmpty)
        {
            return;
        }

        if (!SplineGeometry.TryGetDomain(
                controlPoints,
                knots,
                cmd.SplineDegree,
                out _,
                out _))
        {
            CompilePolylinePoints(controlPoints, cmd, transform);
            return;
        }

        int segmentCount = SplineGeometry.GetScreenSegmentCount(
            controlPoints,
            transform);
        if (segmentCount == 0)
        {
            return;
        }

        Span<Vector2> sampledPoints = stackalloc Vector2[segmentCount + 1];
        if (!SplineGeometry.TryEvaluatePoints(
                cmd.SplineDegree,
                controlPoints,
                knots,
                weights,
                Matrix4x4.Identity,
                sampledPoints))
        {
            return;
        }

        CompilePolylinePoints(sampledPoints, cmd, transform);
    }
    public int VectorIndexCount => _vectorIndicesList.Count;
    public int TextVertexCount => _textVerticesList.Count * 6;
    public int TextIndexCount => _textVerticesList.Count * 6;
    public int TextureVertexCount => _textureVerticesList.Count;
    public int TextureIndexCount => _textureIndicesList.Count;
    public int TextureDrawCallCount
    {
        get
        {
            int count = 0;
            var drawCallCount = _drawCalls.Count;
            for (var drawCallIndex = 0; drawCallIndex < drawCallCount; drawCallIndex++)
            {
                var dc = _drawCalls[drawCallIndex];
                if (dc.Type == DrawCallType.Texture) count++;
            }
            return count;
        }
    }

    public GlyphAtlas Atlas => _atlas;
    public PathAtlas PathAtlas => _pathAtlas;
    public TextureFormat RenderFormat { get; private set; }
    public CompositorOptions Options { get; }
    public ulong PersistentSceneBufferBytes =>
        _uniformBuffer.AllocatedSize +
        _brushesStorageBuffer.AllocatedSize +
        _textStylesStorageBuffer.AllocatedSize +
        (_hintedGlyphPaintBuffer?.AllocatedSize ?? 0UL) +
        (_hintedGlyphPaintRetiringBuffer?.AllocatedSize ?? 0UL) +
        _gradientStopsStorageBuffer.AllocatedSize +
        _vectorVertexBuffer.AllocatedSize +
        _vectorIndexBuffer.AllocatedSize +
        _textVertexBuffer.AllocatedSize +
        _textureVertexBuffer.AllocatedSize +
        _textureIndexBuffer.AllocatedSize;

    private Vector4 ResolveDrawCallBrushColor(Brush? brush)
    {
        Vector4 color = brush is SolidColorBrush solid
            ? ConvertColorToWorkingSpace(solid.Color, solid.ColorSpace)
            : new Vector4(1f, 1f, 1f, 1f);
        color.W *= (brush?.Opacity ?? 1f) * _activeOpacity;
        return color;
    }

    public StaticCompilationContext? ActiveCompilationContext { get; private set; }

    public Compositor(WgpuContext context, TextureFormat? renderFormat = null)
        : this(context, renderFormat, CompositorOptions.Default)
    {
    }

    public Compositor(WgpuContext context, TextureFormat? renderFormat, CompositorOptions options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _deviceIdentity = context.DeviceIdentity;
        _sourceHitTestEmbeddedVisualObserver = TrackEmbeddedVisual;
        _context = context;
        _imageSamplingPath = context.ImageSamplingPath;
        Options = options;
        InitializeColorManagement(renderFormat, options);
        _pipelineCache = new RenderPipelineCache(_context);
        _compute = new ComputeAccelerator(_context);

        // 1. Initialize GPU atlases.
        _atlas = new GlyphAtlas(
            _context,
            options.GlyphAtlasSize,
            Math.Min(options.InitialGlyphAtlasSize, options.GlyphAtlasSize),
            options.ColorGlyphAtlasSize,
            Math.Min(options.InitialColorGlyphAtlasSize, options.ColorGlyphAtlasSize),
            options.GlyphUniformStagingBytes,
            options.GlyphCoverageStagingBytes);
        _pathAtlas = new PathAtlas(
            _context,
            options.PathAtlasSize,
            options.PathAtlasCpuCacheBudgetBytes);
        _hitTestCacheBuilder = new GpuRenderCommandHitTestCacheBuilder(_pathAtlas);

        // 2. Uniform Buffer allocation (Projection Matrix + MVP - 128 bytes)
        _uniformBuffer = new GpuBuffer(
            _context,
            (uint)Marshal.SizeOf<GpuUniforms>(),
            BufferUsage.Uniform | BufferUsage.CopyDst,
            "Compositor Uniform Projection Buffer"
        );

        // Allocate brushes storage buffer for the fixed GPU brush ABI.
        _brushesStorageBuffer = new GpuBuffer(
            _context,
            options.InitialBrushCount * (uint)Marshal.SizeOf<GpuBrush>(),
            BufferUsage.Storage | BufferUsage.CopyDst,
            "Compositor Brushes Storage Buffer"
        );
        _textStylesStorageBuffer = new GpuBuffer(
            _context,
            options.InitialTextStyleCount *
                (uint)Marshal.SizeOf<GpuTextStyle>(),
            BufferUsage.Storage | BufferUsage.CopyDst,
            "Compositor Text Styles Storage Buffer"
        );
        _gradientStopsStorageBuffer = new GpuBuffer(
            _context,
            options.InitialGradientStopCount * (uint)Marshal.SizeOf<GpuGradientStop>(),
            BufferUsage.Storage | BufferUsage.CopyDst,
            "Compositor Gradient Stops Storage Buffer"
        );

        // 3. Dynamic mesh buffer setup (Vertex format: VectorVertex)
        uint initialVertexCount = options.InitialVertexCount;
        uint initialIndexCount = options.InitialIndexCount;
        uint vertexStride = (uint)Marshal.SizeOf<VectorVertex>();

        _vectorVertexBuffer = new GpuBuffer(_context, initialVertexCount * vertexStride, BufferUsage.Vertex | BufferUsage.CopyDst, "Vector Vertex Buffer");
        _vectorIndexBuffer = new GpuBuffer(_context, initialIndexCount * 4, BufferUsage.Index | BufferUsage.CopyDst, "Vector Index Buffer");

        _textVertexBuffer = new GpuBuffer(_context, initialVertexCount * (uint)Marshal.SizeOf<GlyphInstance>(), BufferUsage.Vertex | BufferUsage.CopyDst, "Text Vertex Buffer");

        _textureVertexBuffer = new GpuBuffer(_context, initialVertexCount * vertexStride, BufferUsage.Vertex | BufferUsage.CopyDst, "Texture Vertex Buffer");
        _textureIndexBuffer = new GpuBuffer(_context, initialIndexCount * 4, BufferUsage.Index | BufferUsage.CopyDst, "Texture Index Buffer");

        RegisterExtension(CompositorBuiltInExtensions.StaticDxf, new StaticDxfExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.AcisSolid, new AcisSolidExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.Line3D, new Line3DExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.Hatch, new HatchExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.Spline, new SplineExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.GpuLineSeries, new GpuLineSeriesExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.GpuScatterSeries, new GpuScatterSeriesExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.CustomGrid, new CustomGridExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.Mesh3D, new Mesh3DExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.ImageEffect, new ImageEffectExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.ShaderToy, new ShaderToyExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.WpfShaderEffect, new WpfShaderEffectExtensionPipeline());
        RegisterExtension(CompositorBuiltInExtensions.BackdropMaterial, new BackdropMaterialExtensionPipeline());

        InitializePipelinesAndBindGroups();
        GpuTexture.OnDisposedWithDevice += HandleTextureDisposed;
        DxfStaticBuffer.Disposed += HandleStaticDxfBufferDisposed;
    }

    public void ApplyGaussianBlur(
        GpuTexture source,
        GpuTexture temporary,
        GpuTexture destination,
        float sigmaX,
        float sigmaY)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyGaussianBlur(source, temporary, destination, sigmaX, sigmaY);
        }
    }

    public void ApplyGaussianBlur(
        GpuTexture source,
        GpuTexture temporary,
        GpuTexture destination,
        float sigma) =>
        ApplyGaussianBlur(source, temporary, destination, sigma, sigma);

    public void ApplyBoxBlur(
        GpuTexture source,
        GpuTexture temporary,
        GpuTexture destination,
        float radiusX,
        float radiusY)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyBoxBlur(
                source,
                temporary,
                destination,
                radiusX,
                radiusY);
        }
    }

    public void ApplyBoxBlur(
        GpuTexture source,
        GpuTexture temporary,
        GpuTexture destination,
        float radius) =>
        ApplyBoxBlur(source, temporary, destination, radius, radius);

    public void ApplyDropShadow(
        GpuTexture source,
        GpuTexture temporary,
        GpuTexture destination,
        Vector2 offset,
        Vector4 color,
        float blurRadius)
        => ApplyDropShadow(
            source,
            temporary,
            destination,
            offset,
            color,
            blurRadius,
            blurRadius);

    public void ApplyDropShadow(
        GpuTexture source,
        GpuTexture temporary,
        GpuTexture destination,
        Vector2 offset,
        Vector4 color,
        float blurRadiusX,
        float blurRadiusY)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyDropShadow(
                source,
                temporary,
                destination,
                offset,
                color,
                blurRadiusX,
                blurRadiusY);
        }
    }

    public void ApplyMorphology(
        GpuTexture source,
        GpuTexture temporary,
        GpuTexture destination,
        float radiusX,
        float radiusY,
        bool dilate)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyMorphology(source, temporary, destination, radiusX, radiusY, dilate);
        }
    }

    public void ApplyImageBlend(
        GpuTexture background,
        GpuTexture foreground,
        GpuTexture destination,
        GpuBlendMode blendMode,
        bool linearRgb = true)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyImageBlend(
                background,
                foreground,
                destination,
                blendMode,
                linearRgb);
        }
    }

    public void ApplyImageLighting(
        GpuTexture source,
        GpuTexture destination,
        Vector3 lightPosition,
        uint lightType,
        Vector3 lightTarget,
        float spotExponent,
        Vector4 lightColor,
        float surfaceScale,
        float lightingConstant,
        float shininess,
        float cutoffAngle,
        bool specular)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyImageLighting(
                source,
                destination,
                lightPosition,
                lightType,
                lightTarget,
                spotExponent,
                lightColor,
                surfaceScale,
                lightingConstant,
                shininess,
                cutoffAngle,
                specular);
        }
    }

    public void ApplyMatrixConvolution(
        GpuTexture source,
        GpuTexture destination,
        int kernelWidth,
        int kernelHeight,
        ReadOnlySpan<float> kernel,
        float gain,
        float bias,
        int kernelOffsetX,
        int kernelOffsetY,
        uint tileMode,
        bool convolveAlpha,
        int tileOriginX,
        int tileOriginY,
        int tileWidth,
        int tileHeight)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyMatrixConvolution(
                source,
                destination,
                kernelWidth,
                kernelHeight,
                kernel,
                gain,
                bias,
                kernelOffsetX,
                kernelOffsetY,
                tileMode,
                convolveAlpha,
                tileOriginX,
                tileOriginY,
                tileWidth,
                tileHeight);
        }
    }

    public void ApplyDisplacementMap(
        GpuTexture source,
        GpuTexture displacement,
        GpuTexture destination,
        float scale,
        uint xChannel,
        uint yChannel) =>
        ApplyDisplacementMap(
            source,
            displacement,
            destination,
            new Vector4(scale, 0f, 0f, scale),
            xChannel,
            yChannel);

    public void ApplyDisplacementMap(
        GpuTexture source,
        GpuTexture displacement,
        GpuTexture destination,
        Vector4 transform,
        uint xChannel,
        uint yChannel)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyDisplacementMap(
                source,
                displacement,
                destination,
                transform,
                xChannel,
                yChannel);
        }
    }

    public void ApplyMagnifier(
        GpuTexture source,
        GpuTexture destination,
        Vector4 lensBounds,
        Vector4 outputBounds,
        Vector4 zoomTransform,
        Vector2 inverseInset,
        uint samplingMode,
        Vector2 cubic)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyMagnifier(
                source,
                destination,
                lensBounds,
                outputBounds,
                zoomTransform,
                inverseInset,
                samplingMode,
                cubic);
        }
    }

    public void ApplyArithmeticComposite(
        GpuTexture background,
        GpuTexture foreground,
        GpuTexture destination,
        float k1,
        float k2,
        float k3,
        float k4,
        bool enforcePremultipliedColor)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyArithmeticComposite(
                background,
                foreground,
                destination,
                k1,
                k2,
                k3,
                k4,
                enforcePremultipliedColor);
        }
    }

    public void ApplyColorTable(
        GpuTexture source,
        GpuTexture destination,
        ReadOnlySpan<byte> alpha,
        ReadOnlySpan<byte> red,
        ReadOnlySpan<byte> green,
        ReadOnlySpan<byte> blue)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyColorTable(source, destination, alpha, red, green, blue);
        }
    }

    public void ApplyNonlinearColorFilter(
        GpuTexture source,
        GpuTexture destination,
        ReadOnlySpan<float> matrix,
        bool hsla,
        bool grayscale,
        uint invertStyle,
        float contrast)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyNonlinearColorFilter(
                source,
                destination,
                matrix,
                hsla,
                grayscale,
                invertStyle,
                contrast);
        }
    }

    public void ApplyOverdrawColorFilter(
        GpuTexture source,
        GpuTexture destination,
        ReadOnlySpan<Vector4> colors)
    {
        lock (_context.RenderLock)
        {
            _compute.ApplyOverdrawColorFilter(
                source,
                destination,
                colors);
        }
    }

    private void InitializePipelinesAndBindGroups()
    {
        // 4. Create WebGPU Sampler for font glyph textures (sharp linear bilinear interpolation)
        var samplerDesc = new SamplerDescriptor
        {
            AddressModeU = AddressMode.ClampToEdge,
            AddressModeV = AddressMode.ClampToEdge,
            AddressModeW = AddressMode.ClampToEdge,
            MagFilter = FilterMode.Linear,
            MinFilter = FilterMode.Linear,
            MipmapFilter = MipmapFilterMode.Linear,
            LodMaxClamp = 1f,
            LodMinClamp = 0f,
            MaxAnisotropy = 1
        };
        _atlasSampler = _context.Api.DeviceCreateSampler(_context.Device, &samplerDesc);

        var nearestSamplerDesc = samplerDesc;
        nearestSamplerDesc.MagFilter = FilterMode.Nearest;
        nearestSamplerDesc.MinFilter = FilterMode.Nearest;
        nearestSamplerDesc.MipmapFilter = MipmapFilterMode.Nearest;
        _nearestTextureSampler = _context.Api.DeviceCreateSampler(_context.Device, &nearestSamplerDesc);

        var mipmapSamplerDesc = samplerDesc;
        mipmapSamplerDesc.LodMaxClamp = 32f;
        _mipmapTextureSampler = _context.Api.DeviceCreateSampler(_context.Device, &mipmapSamplerDesc);

        // Create explicit BindGroupLayouts
        _vectorUniformBindGroupLayoutLease =
            CreateVectorUniformLayout();
        _vectorUniformBindGroupLayout =
            _vectorUniformBindGroupLayoutLease.Handle;
        _textUniformBindGroupLayoutLease =
            CreateVectorUniformLayout();
        _textUniformBindGroupLayout =
            _textUniformBindGroupLayoutLease.Handle;
        _textureUniformBindGroupLayoutLease =
            CreateUniformOnlyLayout();
        _textureUniformBindGroupLayout =
            _textureUniformBindGroupLayoutLease.Handle;
        _pathAtlasBindGroupLayoutLease =
            CreateSamplerTextureLayout();
        _pathAtlasBindGroupLayout =
            _pathAtlasBindGroupLayoutLease.Handle;
        _atlasBindGroupLayoutLease =
            CreateTextAtlasLayout();
        _atlasBindGroupLayout =
            _atlasBindGroupLayoutLease.Handle;
        _textureBindGroupLayoutLease =
            CreateSamplerTextureLayout();
        _textureBindGroupLayout =
            _textureBindGroupLayoutLease.Handle;
        _maskBindGroupLayoutLease =
            CreateMaskSamplerTextureLayout();
        _maskBindGroupLayout =
            _maskBindGroupLayoutLease.Handle;
        _retainedGlyphBindGroupLayoutLease =
            CreateRetainedGlyphLayout();
        _retainedGlyphBindGroupLayout =
            _retainedGlyphBindGroupLayoutLease.Handle;

        // Target sample count belongs to the render pipeline. Both target families use
        // the same device resources and explicit binding ABI, so these objects are shared.
        _vectorUniformBindGroupLayoutOffscreen = _vectorUniformBindGroupLayout;
        _textUniformBindGroupLayoutOffscreen = _textUniformBindGroupLayout;
        _textureUniformBindGroupLayoutOffscreen = _textureUniformBindGroupLayout;
        _pathAtlasBindGroupLayoutOffscreen = _pathAtlasBindGroupLayout;
        _atlasBindGroupLayoutOffscreen = _atlasBindGroupLayout;
        _textureBindGroupLayoutOffscreen = _textureBindGroupLayout;
        _maskBindGroupLayoutOffscreen = _maskBindGroupLayout;

        // Create explicit PipelineLayouts to share layouts across dynamic blend pipelines
        var vectorLayouts = stackalloc BindGroupLayout*[3];
        vectorLayouts[0] = _vectorUniformBindGroupLayout;
        vectorLayouts[1] = _pathAtlasBindGroupLayout;
        vectorLayouts[2] = _maskBindGroupLayout;
        var vectorPipelineLayoutDesc = new PipelineLayoutDescriptor
        {
            BindGroupLayoutCount = 3,
            BindGroupLayouts = vectorLayouts
        };
        _vectorPipelineLayoutLease =
            _context.AcquireSharedPipelineLayout(
                BaseDeviceResourceKeys.VectorPipeline,
                &vectorPipelineLayoutDesc);
        _vectorPipelineLayout = _vectorPipelineLayoutLease.Handle;

        _vectorPipelineLayoutOffscreen = _vectorPipelineLayout;

        var textLayouts = stackalloc BindGroupLayout*[3];
        textLayouts[0] = _textUniformBindGroupLayout;
        textLayouts[1] = _atlasBindGroupLayout;
        textLayouts[2] = _maskBindGroupLayout;
        var textPipelineLayoutDesc = new PipelineLayoutDescriptor
        {
            BindGroupLayoutCount = 3,
            BindGroupLayouts = textLayouts
        };
        _textPipelineLayoutLease =
            _context.AcquireSharedPipelineLayout(
                BaseDeviceResourceKeys.TextPipeline,
                &textPipelineLayoutDesc);
        _textPipelineLayout = _textPipelineLayoutLease.Handle;

        _textPipelineLayoutOffscreen = _textPipelineLayout;

        var textureLayouts = stackalloc BindGroupLayout*[3];
        textureLayouts[0] = _textureUniformBindGroupLayout;
        textureLayouts[1] = _textureBindGroupLayout;
        textureLayouts[2] = _maskBindGroupLayout;
        var texturePipelineLayoutDesc = new PipelineLayoutDescriptor
        {
            BindGroupLayoutCount = 3,
            BindGroupLayouts = textureLayouts
        };
        _texturePipelineLayoutLease =
            _context.AcquireSharedPipelineLayout(
                BaseDeviceResourceKeys.TexturePipeline,
                &texturePipelineLayoutDesc);
        _texturePipelineLayout = _texturePipelineLayoutLease.Handle;

        _texturePipelineLayoutOffscreen = _texturePipelineLayout;

        var retainedGlyphLayouts = stackalloc BindGroupLayout*[2];
        retainedGlyphLayouts[0] = _retainedGlyphBindGroupLayout;
        retainedGlyphLayouts[1] = _maskBindGroupLayout;
        var retainedGlyphPipelineLayoutDescriptor = new PipelineLayoutDescriptor
        {
            BindGroupLayoutCount = 2,
            BindGroupLayouts = retainedGlyphLayouts
        };
        _retainedGlyphPipelineLayoutLease =
            _context.AcquireSharedPipelineLayout(
                BaseDeviceResourceKeys.RetainedGlyphPipeline,
                &retainedGlyphPipelineLayoutDescriptor);
        _retainedGlyphPipelineLayout =
            _retainedGlyphPipelineLayoutLease.Handle;

        _retainedGlyphPipelineLayoutOffscreen = _retainedGlyphPipelineLayout;

        if (Options.PrecompileBasePipelines)
        {
            var vecShaderModule = _pipelineCache.GetOrCreateShader(
                "Vector",
                Shaders.VectorShader,
                "VectorShader");
            var solidRectShaderModule = _pipelineCache.GetOrCreateShader(
                "NativeVectorSolidRect",
                Shaders.NativeVectorSolidRectShader,
                "NativeVectorSolidRectShader");
            var textShaderModule = _pipelineCache.GetOrCreateShader(
                "Text",
                Shaders.TextShader,
                "TextShader");
            var texShaderModule = _pipelineCache.GetOrCreateShader(
                "NativeTextureRetainedUnmasked",
                Shaders.NativeTextureRetainedUnmaskedShader,
                "NativeTextureRetainedUnmaskedShader");
            Span<VertexAttribute> vectorAttrs = stackalloc VertexAttribute[8];
            vectorAttrs[0] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 0, ShaderLocation = 0 }; // Position
            vectorAttrs[1] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 8, ShaderLocation = 1 }; // Color
            vectorAttrs[2] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 24, ShaderLocation = 2 }; // TexCoord
            vectorAttrs[3] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 32, ShaderLocation = 3 }; // BrushIndex
            vectorAttrs[4] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 36, ShaderLocation = 4 }; // ShapeSize
            vectorAttrs[5] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 44, ShaderLocation = 5 }; // CornerRadius
            vectorAttrs[6] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 48, ShaderLocation = 6 }; // StrokeThickness
            vectorAttrs[7] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 52, ShaderLocation = 7 }; // ShapeType

            fixed (VertexAttribute* attribsPtr = vectorAttrs)
            {
                Span<VertexBufferLayout> vectorVertexLayouts = stackalloc VertexBufferLayout[1];
                vectorVertexLayouts[0] = new VertexBufferLayout
                {
                    ArrayStride = (uint)Unsafe.SizeOf<VectorVertex>(),
                    StepMode = VertexStepMode.Vertex,
                    AttributeCount = 8,
                    Attributes = attribsPtr
                };

                // Explicit prewarming policy for clients that prefer startup compilation.
                _vectorPipeline = _pipelineCache.GetOrCreateRenderPipeline(
                    "Vector_Unmasked",
                    vecShaderModule,
                    vectorVertexLayouts,
                    "vs_main",
                    "fs_main_unmasked",
                    RenderFormat,
                    PrimitiveTopology.TriangleList,
                    enableBlend: true,
                    sampleCount: Options.PrimarySampleCount,
                    pipelineLayout: _vectorPipelineLayout
                );

                _solidRectPipeline = _pipelineCache.GetOrCreateRenderPipeline(
                    "SolidRect_Unmasked",
                    solidRectShaderModule,
                    vectorVertexLayouts,
                    "vs_solid_rect",
                    "fs_solid_rect_main_unmasked",
                    RenderFormat,
                    PrimitiveTopology.TriangleList,
                    enableBlend: true,
                    sampleCount: Options.PrimarySampleCount,
                    pipelineLayout: _vectorPipelineLayout
                );

                Span<VertexAttribute> textAttrs = stackalloc VertexAttribute[8];
                textAttrs[0] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 0, ShaderLocation = 0 }; // SnappedLogicalPos
                textAttrs[1] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 8, ShaderLocation = 1 }; // BasisX
                textAttrs[2] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 16, ShaderLocation = 2 }; // BasisY
                textAttrs[3] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 24, ShaderLocation = 3 }; // BearSize
                textAttrs[4] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 40, ShaderLocation = 4 }; // TexCoords
                textAttrs[5] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 56, ShaderLocation = 5 }; // Color
                textAttrs[6] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 72, ShaderLocation = 6 }; // ScaleBoldItalicUseMvp
                textAttrs[7] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 88, ShaderLocation = 7 }; // BrushIndex

                fixed (VertexAttribute* textAttribsPtr = textAttrs)
                {
                    Span<VertexBufferLayout> textVertexLayouts = stackalloc VertexBufferLayout[1];
                    textVertexLayouts[0] = new VertexBufferLayout
                    {
                        ArrayStride = (uint)Unsafe.SizeOf<GlyphInstance>(),
                        StepMode = VertexStepMode.Instance,
                        AttributeCount = 8,
                        Attributes = textAttribsPtr
                    };

                    _textPipeline = _pipelineCache.GetOrCreateRenderPipeline(
                        "Text_Unmasked",
                        textShaderModule,
                        textVertexLayouts,
                        "vs_main",
                        "fs_main_unmasked",
                        RenderFormat,
                        PrimitiveTopology.TriangleList,
                        enableBlend: true,
                        sampleCount: Options.PrimarySampleCount,
                        pipelineLayout: _textPipelineLayout
                    );

                    _textPipelineOffscreen = _pipelineCache.GetOrCreateRenderPipeline(
                        "Text_Offscreen_Unmasked",
                        textShaderModule,
                        textVertexLayouts,
                        "vs_main",
                        "fs_main_unmasked",
                        RenderFormat,
                        PrimitiveTopology.TriangleList,
                        enableBlend: true,
                        sampleCount: 1,
                        pipelineLayout: _textPipelineLayoutOffscreen
                    );
                }

                _texturePipeline = _pipelineCache.GetOrCreateRenderPipeline(
                    "Texture_Unmasked",
                    texShaderModule,
                    vectorVertexLayouts,
                    "vs_main",
                    "fs_retained_image_unmasked",
                    RenderFormat,
                    PrimitiveTopology.TriangleList,
                    enableBlend: true,
                    sampleCount: Options.PrimarySampleCount,
                    pipelineLayout: _texturePipelineLayout,
                    sourceAlphaMode: GpuTextureAlphaMode.Premultiplied
                );

                _vectorPipelineOffscreen = _pipelineCache.GetOrCreateRenderPipeline(
                    "Vector_Offscreen_Unmasked",
                    vecShaderModule,
                    vectorVertexLayouts,
                    "vs_main",
                    "fs_main_unmasked",
                    RenderFormat,
                    PrimitiveTopology.TriangleList,
                    enableBlend: true,
                    sampleCount: 1,
                    pipelineLayout: _vectorPipelineLayoutOffscreen
                );

                _solidRectPipelineOffscreen = _pipelineCache.GetOrCreateRenderPipeline(
                    "SolidRect_Offscreen_Unmasked",
                    solidRectShaderModule,
                    vectorVertexLayouts,
                    "vs_solid_rect",
                    "fs_solid_rect_main_unmasked",
                    RenderFormat,
                    PrimitiveTopology.TriangleList,
                    enableBlend: true,
                    sampleCount: 1,
                    pipelineLayout: _vectorPipelineLayoutOffscreen
                );

                _texturePipelineOffscreen = _pipelineCache.GetOrCreateRenderPipeline(
                    "Texture_Offscreen_Unmasked",
                    texShaderModule,
                    vectorVertexLayouts,
                    "vs_main",
                    "fs_retained_image_unmasked",
                    RenderFormat,
                    PrimitiveTopology.TriangleList,
                    enableBlend: true,
                    sampleCount: 1,
                    pipelineLayout: _texturePipelineLayoutOffscreen,
                    sourceAlphaMode: GpuTextureAlphaMode.Premultiplied
                );
            }
        }

        RecreateVectorUniformBindGroups();

        var uBufferEntry = new BindGroupEntry
        {
            Binding = 0,
            Buffer = _uniformBuffer.BufferPtr,
            Offset = 0,
            Size = (uint)Marshal.SizeOf<GpuUniforms>()
        };

        var uDescTexture = new BindGroupDescriptor
        {
            Layout = _textureUniformBindGroupLayout,
            EntryCount = 1,
            Entries = &uBufferEntry
        };
        _textureUniformBindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &uDescTexture);
        _textureUniformBindGroupOffscreen = _textureUniformBindGroup;

        var samplerEntry = new BindGroupEntry
        {
            Binding = 0,
            Sampler = _atlasSampler
        };

        var viewEntry = new BindGroupEntry
        {
            Binding = 1,
            TextureView = _atlas.AtlasTexture.ViewPtr
        };

        var atlasEntries = stackalloc BindGroupEntry[3];
        atlasEntries[0] = samplerEntry;
        atlasEntries[1] = viewEntry;
        atlasEntries[2] = new BindGroupEntry
        {
            Binding = 2,
            TextureView = _atlas.ColorAtlasTexture.ViewPtr
        };

        var atlasDesc = new BindGroupDescriptor
        {
            Layout = _atlasBindGroupLayout,
            EntryCount = 3,
            Entries = atlasEntries
        };
        _atlasBindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &atlasDesc);
        _atlasBindGroupOffscreen = _atlasBindGroup;

        var pathViewEntry = new BindGroupEntry
        {
            Binding = 1,
            TextureView = _pathAtlas.AtlasTexture.ViewPtr
        };
        var pathAtlasEntries = stackalloc BindGroupEntry[2];
        pathAtlasEntries[0] = new BindGroupEntry { Binding = 0, Sampler = _atlasSampler };
        pathAtlasEntries[1] = pathViewEntry;

        var pathAtlasDesc = new BindGroupDescriptor
        {
            Layout = _pathAtlasBindGroupLayout,
            EntryCount = 2,
            Entries = pathAtlasEntries
        };
        _pathAtlasBindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &pathAtlasDesc);
        _pathAtlasBindGroupOffscreen = _pathAtlasBindGroup;
        _boundGlyphAtlasTextureRevision = _atlas.TextureRevision;
        _boundPathAtlasTextureRevision = _pathAtlas.TextureRevision;

        _dummyMaskTexture = new GpuTexture(
            _context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Dummy Mask Texture"
        );
        byte[] dummyData = new byte[] { 255, 255, 255, 255 };
        _dummyMaskTexture.WritePixels(new ReadOnlySpan<byte>(dummyData));
        _dummyMaskSamplingBuffer = new GpuBuffer(
            _context,
            (uint)Marshal.SizeOf<MaskSamplingUniforms>(),
            BufferUsage.Uniform | BufferUsage.CopyDst,
            "Dummy Mask Sampling Uniform Buffer");
        _dummyMaskSamplingBuffer.WriteSingle(new MaskSamplingUniforms());

        var maskEntries = stackalloc BindGroupEntry[3];
        maskEntries[0] = new BindGroupEntry { Binding = 0, Sampler = _atlasSampler };
        maskEntries[1] = new BindGroupEntry { Binding = 1, TextureView = _dummyMaskTexture.ViewPtr };
        maskEntries[2] = new BindGroupEntry
        {
            Binding = 2,
            Buffer = _dummyMaskSamplingBuffer.BufferPtr,
            Offset = 0,
            Size = (uint)Marshal.SizeOf<MaskSamplingUniforms>()
        };

        var bgDescMask = new BindGroupDescriptor
        {
            Layout = _maskBindGroupLayout,
            EntryCount = 3,
            Entries = maskEntries
        };
        _dummyMaskBindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &bgDescMask);
        _dummyMaskBindGroupOffscreen = _dummyMaskBindGroup;
    }

    private void RecreateVectorUniformBindGroups()
    {
        var vectorEntries = stackalloc BindGroupEntry[3];
        vectorEntries[0] = new BindGroupEntry
        {
            Binding = 0,
            Buffer = _uniformBuffer.BufferPtr,
            Offset = 0,
            Size = (uint)Marshal.SizeOf<GpuUniforms>()
        };
        vectorEntries[1] = new BindGroupEntry
        {
            Binding = 1,
            Buffer = _brushesStorageBuffer.BufferPtr,
            Offset = 0,
            Size = _brushesStorageBuffer.Size
        };
        vectorEntries[2] = new BindGroupEntry
        {
            Binding = 2,
            Buffer = _gradientStopsStorageBuffer.BufferPtr,
            Offset = 0,
            Size = _gradientStopsStorageBuffer.Size
        };

        var vectorDescriptor = new BindGroupDescriptor
        {
            Layout = _vectorUniformBindGroupLayout,
            EntryCount = 3,
            Entries = vectorEntries
        };
        BindGroup* vectorReplacement =
            _context.Api.DeviceCreateBindGroup(
                _context.Device,
                &vectorDescriptor);
        var textEntries = stackalloc BindGroupEntry[3];
        textEntries[0] = vectorEntries[0];
        textEntries[1] = new BindGroupEntry
        {
            Binding = 1,
            Buffer = _textStylesStorageBuffer.BufferPtr,
            Offset = 0,
            Size = _textStylesStorageBuffer.Size
        };
        textEntries[2] = vectorEntries[2];
        var textDescriptor = new BindGroupDescriptor
        {
            Layout = _textUniformBindGroupLayout,
            EntryCount = 3,
            Entries = textEntries
        };
        BindGroup* textReplacement =
            _context.Api.DeviceCreateBindGroup(
                _context.Device,
                &textDescriptor);

        if (vectorReplacement == null || textReplacement == null)
        {
            if (vectorReplacement != null)
                _context.Api.BindGroupRelease(vectorReplacement);
            if (textReplacement != null)
                _context.Api.BindGroupRelease(textReplacement);
            throw new InvalidOperationException(
                "Failed to create compositor scene-state bind groups.");
        }

        BindGroup* previous = _vectorUniformBindGroup;
        BindGroup* previousOffscreen = _vectorUniformBindGroupOffscreen;
        BindGroup* previousText = _textUniformBindGroup;
        BindGroup* previousTextOffscreen =
            _textUniformBindGroupOffscreen;
        _vectorUniformBindGroup = vectorReplacement;
        _vectorUniformBindGroupOffscreen = vectorReplacement;
        _textUniformBindGroup = textReplacement;
        _textUniformBindGroupOffscreen = textReplacement;
        if (previous != null)
        {
            _context.QueueBindGroupDisposal((nint)previous);
        }
        if (previousOffscreen != null && previousOffscreen != previous)
        {
            _context.QueueBindGroupDisposal((nint)previousOffscreen);
        }
        if (previousText != null)
        {
            _context.QueueBindGroupDisposal((nint)previousText);
        }
        if (previousTextOffscreen != null &&
            previousTextOffscreen != previousText)
        {
            _context.QueueBindGroupDisposal(
                (nint)previousTextOffscreen);
        }
    }

    private void RefreshAtlasBindGroupsIfNeeded()
    {
        if (_boundGlyphAtlasTextureRevision != _atlas.TextureRevision)
        {
            if (_atlasBindGroup != null)
            {
                _context.QueueBindGroupDisposal((nint)_atlasBindGroup);
            }
            if (_atlasBindGroupOffscreen != null && _atlasBindGroupOffscreen != _atlasBindGroup)
            {
                _context.QueueBindGroupDisposal((nint)_atlasBindGroupOffscreen);
            }

            var entries = stackalloc BindGroupEntry[3];
            entries[0] = new BindGroupEntry { Binding = 0, Sampler = _atlasSampler };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = _atlas.AtlasTexture.ViewPtr };
            entries[2] = new BindGroupEntry { Binding = 2, TextureView = _atlas.ColorAtlasTexture.ViewPtr };
            var descriptor = new BindGroupDescriptor
            {
                Layout = _atlasBindGroupLayout,
                EntryCount = 3,
                Entries = entries
            };
            _atlasBindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &descriptor);
            _atlasBindGroupOffscreen = _atlasBindGroup;
            _boundGlyphAtlasTextureRevision = _atlas.TextureRevision;
        }

        if (_boundPathAtlasTextureRevision != _pathAtlas.TextureRevision)
        {
            if (_pathAtlasBindGroup != null)
            {
                _context.QueueBindGroupDisposal((nint)_pathAtlasBindGroup);
            }
            if (_pathAtlasBindGroupOffscreen != null &&
                _pathAtlasBindGroupOffscreen != _pathAtlasBindGroup)
            {
                _context.QueueBindGroupDisposal((nint)_pathAtlasBindGroupOffscreen);
            }

            var entries = stackalloc BindGroupEntry[2];
            entries[0] = new BindGroupEntry { Binding = 0, Sampler = _atlasSampler };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = _pathAtlas.AtlasTexture.ViewPtr };
            var descriptor = new BindGroupDescriptor
            {
                Layout = _pathAtlasBindGroupLayout,
                EntryCount = 2,
                Entries = entries
            };
            _pathAtlasBindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &descriptor);
            _pathAtlasBindGroupOffscreen = _pathAtlasBindGroup;
            _boundPathAtlasTextureRevision = _pathAtlas.TextureRevision;
        }
    }

    public void RenderScene(
        Visual root,
        uint logicalWidth,
        uint logicalHeight,
        uint renderTargetWidth,
        uint renderTargetHeight,
        float dpiScale,
        TextureView* targetView)
    {
        RenderScene(
            root,
            logicalWidth,
            logicalHeight,
            renderTargetWidth,
            renderTargetHeight,
            RenderTargetViewport.Full(renderTargetWidth, renderTargetHeight),
            dpiScale,
            targetView);
    }

    public void RenderScene(
        Visual root,
        CompositorHostFrame hostFrame,
        TextureView* targetView)
    {
        if (!hostFrame.IsValid)
        {
            return;
        }

        RenderScene(
            root,
            hostFrame.LogicalPixelWidth,
            hostFrame.LogicalPixelHeight,
            hostFrame.RenderTargetWidth,
            hostFrame.RenderTargetHeight,
            hostFrame.RenderTargetViewport,
            hostFrame.DpiScale,
            targetView);
    }

    public void RenderScene(
        Visual root,
        uint logicalWidth,
        uint logicalHeight,
        uint renderTargetWidth,
        uint renderTargetHeight,
        RenderTargetViewport renderTargetViewport,
        float dpiScale,
        TextureView* targetView)
    {
        var previousRenderTargetWidth = _explicitRenderTargetWidth;
        var previousRenderTargetHeight = _explicitRenderTargetHeight;
        var previousRenderTargetViewport = _explicitRenderTargetViewport;
        var previousDpiScale = _explicitDpiScale;
        renderTargetWidth = Math.Max(1u, renderTargetWidth);
        renderTargetHeight = Math.Max(1u, renderTargetHeight);
        _explicitRenderTargetWidth = renderTargetWidth;
        _explicitRenderTargetHeight = renderTargetHeight;
        _explicitRenderTargetViewport = NormalizeRenderTargetViewport(
            renderTargetViewport,
            renderTargetWidth,
            renderTargetHeight);
        _explicitDpiScale = float.IsFinite(dpiScale) && dpiScale > 0f ? dpiScale : 1f;

        try
        {
            RenderScene(root, logicalWidth, logicalHeight, targetView);
        }
        finally
        {
            _explicitRenderTargetWidth = previousRenderTargetWidth;
            _explicitRenderTargetHeight = previousRenderTargetHeight;
            _explicitRenderTargetViewport = previousRenderTargetViewport;
            _explicitDpiScale = previousDpiScale;
        }
    }

    /// <summary>
    /// Renders a managed scene in pre-culled horizontal bands covering <c>[0, height)</c>.
    /// The caller supplies <paramref name="buildBandRoot"/> which builds or clips visuals for
    /// each active band; each strip renders with exact hardware <see cref="DamageRect"/> scissors.
    /// </summary>
    public void RenderSceneBands(
        uint width,
        uint height,
        float dpiScale,
        TextureView* targetView,
        int bandCount,
        Func<SceneBandRange, Visual> buildBandRoot,
        int? dirtyTop = null,
        int? dirtyBottom = null,
        bool preserveInitialTarget = false,
        uint align = 16u,
        uint minBandHeight = 64u)
    {
        ArgumentNullException.ThrowIfNull(buildBandRoot);
        if (width == 0u || height == 0u)
        {
            return;
        }
        float safeDpi = float.IsFinite(dpiScale) && dpiScale > 0f ? dpiScale : 1f;
        uint[] splits = SceneBandPartitioner.ComputeBandSplits(height, bandCount, align, minBandHeight);
        var active = SceneBandPartitioner.GetActiveBands(splits, dirtyTop, dirtyBottom);
        if (active.Count == 0)
        {
            return;
        }

        bool prevPreserve = PreserveTarget;
        Rect? prevDamage = DamageRect;
        bool prevPreculled = BandPreculled;
        float invScale = 1f / safeDpi;
        float logicalWidth = width * invScale;
        try
        {
            for (int i = 0; i < active.Count; i++)
            {
                var band = active[i];
                Visual bandRoot = buildBandRoot(band);
                PreserveTarget = preserveInitialTarget || i > 0;
                DamageRect = new Rect(0f, band.Y0 * invScale, logicalWidth, band.Height * invScale);
                BandPreculled = true;
                RenderScene(bandRoot, width, height, width, height, safeDpi, targetView);
            }
        }
        finally
        {
            PreserveTarget = prevPreserve;
            DamageRect = prevDamage;
            BandPreculled = prevPreculled;
        }
    }

    public void RenderScene(Visual root, uint width, uint height, TextureView* targetView)
    {
        if (RequiresColorManagedPresentationResolve(_presentationFormat))
        {
            RenderSceneColorManaged(root, width, height, targetView, _presentationFormat);
            return;
        }

        var retriedAfterPathAtlasReset = false;
        var retriedWithAtlas = false;
        while (true)
        {
            _wavefrontFrameEnabled =
                VectorEngine == VectorRenderingEngine.Wavefront &&
                !retriedWithAtlas;
            Exception? frameFailure = null;
            try
            {
                try
                {
                    RenderSceneCore(root, width, height, targetView);
                    return;
                }
                catch (WavefrontFrameFallbackException)
                {
                    InvalidateChangedArea();
                    if (retriedWithAtlas)
                    {
                        throw;
                    }

                    retriedWithAtlas = true;
                    retriedAfterPathAtlasReset = false;
                    _compiledSceneReusable = false;
                    ReturnPendingMaskTexturesToPool();
                    ProGpuSceneDiagnostics.WriteLine(
                        "[Compositor] Retrying the experimental Wavefront frame with the ordered Atlas renderer because the scene uses unsupported or mixed content.");
                }
                catch (RasterOperationPresentationFallbackException)
                {
                    InvalidateChangedArea();
                    RenderRasterOperationPresentation(
                        root,
                        width,
                        height,
                        targetView);
                    _lastChangedArea = new Rect(0f, 0f, width, height);
                    return;
                }
                catch (PathAtlasCapacityExceededException)
                {
                    InvalidateChangedArea();
                    if (retriedAfterPathAtlasReset)
                    {
                        throw CreatePathAtlasTerminalException(_pathAtlas);
                    }

                    retriedAfterPathAtlasReset = true;
                    _pathAtlas.ResetForRenderRetry();
                    _compiledSceneReusable = false;
                    ReturnPendingMaskTexturesToPool();
                    ProGpuSceneDiagnostics.WriteLine(
                        "[Compositor] Retrying frame compilation after recoverable PathAtlas capacity exhaustion.");
                }
            }
            catch (Exception failure) { InvalidateChangedArea(); frameFailure = failure; throw; }
            finally
            {
                _wavefrontFrameEnabled = false;
                ReleaseFrameRetainedResourcesPreserving(frameFailure);
            }
        }
    }

    private void ReleaseFrameRetainedResources()
    {
        try { RetainedResourceLease.DisposeAll(_frameRetainedResources); }
        finally { _frameRetainedResources.Clear(); }
    }

    private void ReleaseFrameRetainedResourcesPreserving(Exception? frameFailure)
    {
        if (frameFailure is null)
        {
            ReleaseFrameRetainedResources();
            return;
        }
        try { ReleaseFrameRetainedResources(); }
        catch (Exception cleanup)
        {
            try { frameFailure.Data["RetainedFrameResourceCleanupFailure"] = cleanup; }
            catch { }
        }
    }

    private void RenderRasterOperationPresentation(
        Visual root,
        uint logicalWidth,
        uint logicalHeight,
        TextureView* targetView)
    {
        uint targetWidth = _explicitRenderTargetWidth ?? Math.Max(1u, logicalWidth);
        uint targetHeight = _explicitRenderTargetHeight ?? Math.Max(1u, logicalHeight);
        RenderTargetViewport viewport = NormalizeRenderTargetViewport(
            _explicitRenderTargetViewport ?? RenderTargetViewport.Full(targetWidth, targetHeight),
            targetWidth,
            targetHeight);
        uint presentationWidth = Math.Max(1u, RoundNonNegativeToUInt(viewport.Width));
        uint presentationHeight = Math.Max(1u, RoundNonNegativeToUInt(viewport.Height));
        if (_rasterPresentationTexture is null ||
            _rasterPresentationTexture.Width != presentationWidth ||
            _rasterPresentationTexture.Height != presentationHeight ||
            _rasterPresentationTexture.Format != RenderFormat)
        {
            _rasterPresentationTexture?.Dispose();
            _rasterPresentationTexture = new GpuTexture(
                _context,
                presentationWidth,
                presentationHeight,
                RenderFormat,
                TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                "Raster-operation presentation",
                alphaMode: GpuTextureAlphaMode.Premultiplied);
        }
        _rasterPresentationLastUsedFrame = _frameNumber;

        float dpiScale = _explicitDpiScale ?? _currentDpiScale;
        RenderOffscreen(
            root,
            logicalWidth,
            logicalHeight,
            _rasterPresentationTexture,
            padding: 0f,
            dpiScale: dpiScale,
            clearColor: ClearColor,
            loadExistingContents: false,
            includeRootTransform: true,
            includeRootVisualState: true);

        if (RequiresColorManagedPresentationResolve(_presentationFormat))
        {
            ResolveWorkingTextureToTargetView(
                _rasterPresentationTexture,
                targetView,
                _presentationFormat,
                new GpuTextureBlitViewport(
                    viewport.X,
                    viewport.Y,
                    viewport.Width,
                    viewport.Height));
            return;
        }

        Vector4 clear = ClearColor;
        GpuTextureBlitter.Blit(
            _rasterPresentationTexture,
            targetView,
            RenderFormat,
            new GpuTextureBlitViewport(
                viewport.X,
                viewport.Y,
                viewport.Width,
                viewport.Height),
            new Color
            {
                R = clear.X,
                G = clear.Y,
                B = clear.Z,
                A = clear.W
            });
    }

    private void ReleaseIdleRasterPresentationTexture()
    {
        if (_rasterPresentationTexture is null ||
            _frameNumber - _rasterPresentationLastUsedFrame <
                AdvancedBlendShrinkDelayFrames)
        {
            return;
        }

        _rasterPresentationTexture.Dispose();
        _rasterPresentationTexture = null;
    }

    private void RenderSceneCore(Visual root, uint width, uint height, TextureView* targetView)
    {
        if (_isDisposed) return;

        using var currentContextScope = WgpuContext.PushCurrent(_context);

        _context.CleanupPendingResources();

        var wavefrontEnabled = _wavefrontFrameEnabled;
        if (wavefrontEnabled)
        {
            _wavefrontFramePathCount = 0;
            (_wavefrontEngine ??= new WavefrontVectorEngine(_context)).BeginFrame();
        }

        _currentWidth = width;
        _currentHeight = height;
        _currentDpiScale = _explicitDpiScale ?? 1.0f;
        if (!_explicitDpiScale.HasValue &&
            _context.Window != null &&
            width == (uint)_context.Window.Size.X &&
            height == (uint)_context.Window.Size.Y)
        {
            _currentDpiScale = (float)DisplayScaleResolver.ResolveWindowDisplayScale(_context.Window);
        }

        long totalStarted =
            System.Diagnostics.Stopwatch.GetTimestamp();
        long compileStarted = totalStarted;
        _pathAtlas.CleanupFrame(
            _explicitRenderTargetWidth ?? width,
            _explicitRenderTargetHeight ?? height);
        var pathAtlasGenerationAtCompilationStart = _pathAtlas.Generation;
        _activeLayerTextureOwners.Clear();
        BeginAutoLayerCacheFrame();
        BeginAnalyticDropShadowFrame();

        // Invoke pre-render actions (e.g. measure/arrange popups in UI framework)
        PreRender?.Invoke(width, height);

        IReadOnlyList<Visual>? externalLayers = GetExternalLayers?.Invoke();
        Visual? activeToolTip = GetTooltip?.Invoke();
        bool hasDynamicDiagnostics = RenderDiagnostics != null && (HasDynamicDiagnostics?.Invoke() ?? true);

        // 1. Calculate orthographic projection matrix for modern 2D rendering
        // Maps X in [0, width] to [-1, 1], and Y in [0, height] to [1, -1]
        var projection = new Matrix4x4(
            2.0f / width, 0f, 0f, 0f,
            0f, -2.0f / height, 0f, 0f,
            0f, 0f, 1f, 0f,
            -1.0f, 1.0f, 0f, 1.0f
        );
        _currentProjection = projection;

        bool reuseCompiledScene = !wavefrontEnabled && CanReuseCompiledScene(
            root,
            width,
            height,
            externalLayers,
            activeToolTip,
            hasDynamicDiagnostics);
        bool requiresSolidRoundedSpecializationRecompile = false;
        ResetIncrementalScenePageFrameMetrics();
        ResetMaskClassificationFrameMetrics();

        _useGpuTransformsActive = false;
        _cameraViewMatrix = Matrix4x4.Identity;
        if (reuseCompiledScene)
        {
            _hasGpuTransformsInFrame = _compiledSceneHasGpuTransforms;
            _gpuTransformsCameraView = _compiledSceneGpuTransformsCameraView;
            MarkCompiledSceneResourcesUsed();
        }
        else
        {
            _hasGpuTransformsInFrame = false;
            _gpuTransformsCameraView = Matrix4x4.Identity;
            _compiledSceneContainsDrawingVisual = false;
            _embeddedVisualsInFrame.Clear();
            _embeddedVisualsBeingCompiled.Clear();
            BeginIncrementalScenePageCompile();
        }

        // 2. Clear CPU collection batch lists and active brushes
        if (!reuseCompiledScene)
        {
            ReleaseCompiledRenderBundle();
            ReleaseCompiledSceneAnalyticMaskResources();
            ReleaseCompiledSceneRetainedResources();
            _currentSolidRoundedPrimitiveCount = 0;
            ClearActiveBrushes();
            _activeTextStyles.Clear();
            _hintedGlyphPaints?.Clear();
            _legacyTextVertexCount = 0;
            _activeGradientStops.Clear();
            _vectorVerticesList.Clear();
            _vectorIndicesList.Clear();
            _textVerticesList.Clear();
            _textureVerticesList.Clear();
            _textureIndicesList.Clear();
            _drawCalls.Clear();
            _pendingVectorStart = 0u;
            _pendingTextStart = 0u;
            _hitTestCacheBuilder.Clear();
            SetAsideLastHitTestIndex();
            ClearDeferredHitTestSnapshot();
            if (Options.EnableGpuHitTesting && Options.DeferGpuHitTestIndexToQuery)
            {
                ScheduleDeferredHitTestSnapshot(root, externalLayers, activeToolTip);
            }

            _clipStack.Clear();
            _clipScopeIsGeometryMask.Clear();
            _activeClipRect = null;

            _opacityStack.Clear();
            _activeOpacity = 1.0f;
            _currentBatchType = BatchType.None;

            _blendModeStack.Clear();
            _activeBlendMode = GpuBlendMode.SrcOver;
            _maskStack.Clear();
            ReturnMaskRenderPassDrawCallLists();
            _masksToReturnToPool.Clear();
        }

        var extensionFrame = BeginExtensionFrame();
        bool glyphBatchActive = false;
        CommandEncoder* encoder = null;
        int preparedExtensionDrawCallRestoreStart = -1;
        bool renderBundleRecorded = false;
        ChangedAreaFramePlan changedAreaPlan = default;
        bool keepPrimaryMsaa = false;
        double compileTimeMs;
        double uploadTimeMs;
        long uploadStarted;
        long passStarted;
        try
        {

        if (reuseCompiledScene)
        {
            goto SceneCompilationComplete;
        }

        _textLayoutCacheCompilationGeneration++;
        _atlas.BeginBatch();
        glyphBatchActive = true;

        bool savedSuspendHitTestForDeferred = _suspendHitTestCacheWrites;
        if (!ShouldCollectHitTestDuringRender)
        {
            _suspendHitTestCacheWrites = true;
        }
        try
        {
        // 3. Compile Layer 0: Root Visual Scene (with optional single-pass multi-rect
        // partial damage or parallel horizontal banding)
        bool savedHasRenderCullRect = _hasRenderCullRect;
        Rect savedRenderCullRect = _renderCullRect;
        bool multiDamageActive = ActiveCompilationContext == null && _activeMultiDamageRectCount > 1;
        if (multiDamageActive)
        {
            Rect viewportLogicalRect = new(0f, 0f, width, height);
            try
            {
                for (int d = 0; d < _activeMultiDamageRectCount; d++)
                {
                    Rect dmgRect = _activeMultiDamageRects[d];
                    Rect clampedDmg = IntersectRect(viewportLogicalRect, dmgRect);
                    if (clampedDmg.Width <= 0f || clampedDmg.Height <= 0f)
                    {
                        continue;
                    }

                    _renderCullRect = clampedDmg;
                    _hasRenderCullRect = true;
                    PushClipRect(clampedDmg, Matrix4x4.Identity);
                    try
                    {
                        _pendingVectorStart = (uint)_vectorIndicesList.Count;
                        _pendingTextStart = (uint)_textVerticesList.Count;
                        if (PreserveTarget && _clearDamageRegionOnPreserveTarget)
                        {
                            EmitPreserveTargetDamageClearQuad(clampedDmg);
                        }

                        _pendingVectorStart = (uint)_vectorIndicesList.Count;
                        _pendingTextStart = (uint)_textVerticesList.Count;
                        CompileVisualTree(root, Matrix4x4.Identity);
                        CommitPendingDrawCalls();

                        if (externalLayers != null && externalLayers.Count > 0)
                        {
                            for (int i = 0; i < externalLayers.Count; i++)
                            {
                                _pendingVectorStart = (uint)_vectorIndicesList.Count;
                                _pendingTextStart = (uint)_textVerticesList.Count;
                                CompileVisualTree(externalLayers[i], Matrix4x4.Identity);
                                CommitPendingDrawCalls();
                            }
                        }

                        if (activeToolTip != null)
                        {
                            _pendingVectorStart = (uint)_vectorIndicesList.Count;
                            _pendingTextStart = (uint)_textVerticesList.Count;
                            CompileVisualTree(activeToolTip, Matrix4x4.Identity);
                            CommitPendingDrawCalls();
                        }
                    }
                    finally
                    {
                        PopClipRect();
                    }
                }
            }
            finally
            {
                _hasRenderCullRect = savedHasRenderCullRect;
                _renderCullRect = savedRenderCullRect;
            }
        }
        else
        {
            if (ActiveCompilationContext == null)
            {
                Rect viewportLogicalRect = new(0f, 0f, width, height);
                _renderCullRect = DamageRect.HasValue
                    ? IntersectRect(viewportLogicalRect, DamageRect.Value)
                    : viewportLogicalRect;
                _hasRenderCullRect = true;
            }
            else
            {
                _hasRenderCullRect = false;
            }
            try
            {
                _pendingVectorStart = (uint)_vectorIndicesList.Count;
                _pendingTextStart = (uint)_textVerticesList.Count;
                if (PreserveTarget && DamageRect.HasValue && _clearDamageRegionOnPreserveTarget)
                {
                    EmitPreserveTargetDamageClearQuad(DamageRect.Value);
                }

                _pendingVectorStart = (uint)_vectorIndicesList.Count;
                _pendingTextStart = (uint)_textVerticesList.Count;
                if (!TryCompileVisualTreeInParallelBands(root, width, height, _currentDpiScale))
                {
                    CompileVisualTree(root, Matrix4x4.Identity);
                    CommitPendingDrawCalls();
                }
            }
            finally
            {
                _hasRenderCullRect = savedHasRenderCullRect;
                _renderCullRect = savedRenderCullRect;
            }
        }

        // 4. Compile Layer 1: Active Popups / External Layers (in proper Z-order)
        if (!multiDamageActive && externalLayers != null && externalLayers.Count > 0)
        {
            var savedActiveClipRect = _activeClipRect;
            var savedClipStack = RentStackSnapshot(_clipStack, out var savedClipStackCount);
            var savedClipScopeIsGeometryMask = RentStackSnapshot(_clipScopeIsGeometryMask, out var savedClipScopeIsGeometryMaskCount);
            var savedActiveOpacity = _activeOpacity;
            var savedOpacityStack = RentStackSnapshot(_opacityStack, out var savedOpacityStackCount);

            try
            {
                for (int i = 0; i < externalLayers.Count; i++)
                {
                    _activeClipRect = null;
                    _clipStack.Clear();
                    _clipScopeIsGeometryMask.Clear();
                    _activeOpacity = 1.0f;
                    _opacityStack.Clear();

                    var layer = externalLayers[i];
                    _pendingVectorStart = (uint)_vectorIndicesList.Count;
                    _pendingTextStart = (uint)_textVerticesList.Count;

                    CompileVisualTree(layer, Matrix4x4.Identity);
                    CommitPendingDrawCalls();
                }
            }
            finally
            {
                _activeClipRect = savedActiveClipRect;
                RestoreStack(ref _clipStack, savedClipStack, savedClipStackCount);
                RestoreClipScopeStack(savedClipScopeIsGeometryMask, savedClipScopeIsGeometryMaskCount);
                _activeOpacity = savedActiveOpacity;
                RestoreStack(ref _opacityStack, savedOpacityStack, savedOpacityStackCount);
                ReturnStackSnapshot(savedClipStack, savedClipStackCount);
                ReturnStackSnapshot(savedClipScopeIsGeometryMask, savedClipScopeIsGeometryMaskCount);
                ReturnStackSnapshot(savedOpacityStack, savedOpacityStackCount);
            }
        }

        // 5. Compile Layer 2: Tooltips
        if (!multiDamageActive && activeToolTip != null)
        {
            var savedActiveClipRect = _activeClipRect;
            var savedClipStack = RentStackSnapshot(_clipStack, out var savedClipStackCount);
            var savedClipScopeIsGeometryMask = RentStackSnapshot(_clipScopeIsGeometryMask, out var savedClipScopeIsGeometryMaskCount);
            var savedActiveOpacity = _activeOpacity;
            var savedOpacityStack = RentStackSnapshot(_opacityStack, out var savedOpacityStackCount);

            try
            {
                _activeClipRect = null;
                _clipStack.Clear();
                _clipScopeIsGeometryMask.Clear();
                _activeOpacity = 1.0f;
                _opacityStack.Clear();

                _pendingVectorStart = (uint)_vectorIndicesList.Count;
                _pendingTextStart = (uint)_textVerticesList.Count;

                CompileVisualTree(activeToolTip, Matrix4x4.Identity);
                CommitPendingDrawCalls();
            }
            finally
            {
                _activeClipRect = savedActiveClipRect;
                RestoreStack(ref _clipStack, savedClipStack, savedClipStackCount);
                RestoreClipScopeStack(savedClipScopeIsGeometryMask, savedClipScopeIsGeometryMaskCount);
                _activeOpacity = savedActiveOpacity;
                RestoreStack(ref _opacityStack, savedOpacityStack, savedOpacityStackCount);
                ReturnStackSnapshot(savedClipStack, savedClipStackCount);
                ReturnStackSnapshot(savedClipScopeIsGeometryMask, savedClipScopeIsGeometryMaskCount);
                ReturnStackSnapshot(savedOpacityStack, savedOpacityStackCount);
            }
        }
        }
        finally
        {
            _suspendHitTestCacheWrites = savedSuspendHitTestForDeferred;
        }

        if (ShouldCollectHitTestDuringRender)
        {
            PublishHitTestIndex();
        }

        // 6. Compile Layer 3: Adorner / DevTools bounds highlights
        if (RenderDiagnostics != null)
        {
            var savedActiveClipRect = _activeClipRect;
            var savedClipStack = RentStackSnapshot(_clipStack, out var savedClipStackCount);
            var savedClipScopeIsGeometryMask = RentStackSnapshot(_clipScopeIsGeometryMask, out var savedClipScopeIsGeometryMaskCount);
            var savedActiveOpacity = _activeOpacity;
            var savedOpacityStack = RentStackSnapshot(_opacityStack, out var savedOpacityStackCount);

            try
            {
                _activeClipRect = null;
                _clipStack.Clear();
                _clipScopeIsGeometryMask.Clear();
                _activeOpacity = 1.0f;
                _opacityStack.Clear();

                _pendingVectorStart = (uint)_vectorIndicesList.Count;
                _pendingTextStart = (uint)_textVerticesList.Count;

                var diagContext = new DrawingContext();
                RenderDiagnostics(diagContext, width, height);
                var diagnosticCommands = diagContext.Commands;
                var diagnosticCommandCount = diagnosticCommands.Count;
                for (var commandIndex = 0; commandIndex < diagnosticCommandCount; commandIndex++)
                {
                    var cmd = diagnosticCommands[commandIndex];
                    // Match normal visual compilation: path compilation composes its
                    // recorded transform internally, while every other command expects
                    // the complete active transform from its caller.
                    var activeTransform = cmd.Type != RenderCommandType.DrawPath &&
                        cmd.Transform != default
                            ? cmd.Transform
                            : Matrix4x4.Identity;
                    switch (cmd.Type)
                    {
                        case RenderCommandType.DrawRect:
                            CompileRectCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawPath:
                            CompilePathCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawHatch:
                            CompileHatchCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawAcisSolid:
                            CompileAcisCommand(diagContext, cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawText:
                            CompileTextCommand(cmd, null, activeTransform);
                            break;
                        case RenderCommandType.DrawHintedGlyphs:
                            CompileHintedGlyphCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawTexture:
                            CompileTextureCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.PushClip:
                            PushClipRect(cmd.Rect, activeTransform);
                            break;
                        case RenderCommandType.PopClip:
                            PopClipRect();
                            break;
                        case RenderCommandType.PushOpacity:
                            PushOpacityValue(cmd.FontSize);
                            break;
                        case RenderCommandType.PopOpacity:
                            PopOpacityValue();
                            break;
                        case RenderCommandType.DrawLine:
                            CompileLineCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawLine3D:
                            CompileLine3DCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawEllipse:
                            CompileEllipseCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawDotGrid:
                            CompileDotGridCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawDeviceDotGrid:
                            CompileDeviceDotGridCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawCircle:
                            CompileCircleCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawRoundedRect:
                            CompileRoundedRectCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawBezier:
                            CompileBezierCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawCubicBezier:
                            CompileCubicBezierCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawPolyline:
                            CompilePolylineCommand(diagContext, cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawSpline:
                            CompileSplineCommand(diagContext, cmd, activeTransform);
                            break;
                        case RenderCommandType.FillTriangle:
                            CompileFillTriangleCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawVertexMesh:
                            CompileVertexMeshCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawPointBatch:
                            CompilePointBatchCommand(diagContext, cmd, activeTransform);
                            break;
                        case RenderCommandType.FillQuad:
                            CompileFillQuadCommand(cmd, activeTransform);
                            break;
                        case RenderCommandType.DrawStaticDxf:
                            CommitPendingDrawCalls();
                            _drawCalls.Add(new CompositorDrawCall
                            {
                                Type = DrawCallType.StaticDxf,
                                StaticBuffer = cmd.StaticBuffer,
                                Transform = activeTransform,
                                ClipRect = _activeClipRect,
                                MaskTexture = _maskStack.Count > 0 ? _maskStack.Peek().Texture : null,
                                MaskBindGroupOverride = GetActiveMaskBindGroupOverride(),
                                BlendMode = _activeBlendMode
                            });
                            _pendingVectorStart = (uint)_vectorIndicesList.Count;
                            _pendingTextStart = (uint)_textVerticesList.Count;
                            break;
                    }
                }
                CommitPendingDrawCalls();
            }
            finally
            {
                _activeClipRect = savedActiveClipRect;
                RestoreStack(ref _clipStack, savedClipStack, savedClipStackCount);
                RestoreClipScopeStack(savedClipScopeIsGeometryMask, savedClipScopeIsGeometryMaskCount);
                _activeOpacity = savedActiveOpacity;
                RestoreStack(ref _opacityStack, savedOpacityStack, savedOpacityStackCount);
                ReturnStackSnapshot(savedClipStack, savedClipStackCount);
                ReturnStackSnapshot(savedClipScopeIsGeometryMask, savedClipScopeIsGeometryMaskCount);
                ReturnStackSnapshot(savedOpacityStack, savedOpacityStackCount);
            }
        }

SceneCompilationComplete:
        if (!reuseCompiledScene)
        {
            TrimTextLayoutCache();
            requiresSolidRoundedSpecializationRecompile =
                (_previousSolidRoundedPrimitiveCount >= SolidRoundedSpecializationThreshold) !=
                (_currentSolidRoundedPrimitiveCount >= SolidRoundedSpecializationThreshold);
            _previousSolidRoundedPrimitiveCount = _currentSolidRoundedPrimitiveCount;
        }
        if (glyphBatchActive)
        {
            glyphBatchActive = false;
            _atlas.EndBatch();
        }

        // Wavefront currently composites one frame-wide compute layer after the
        // ordered Atlas pass. Mixing the two would reorder content. Retry the
        // complete frame transaction through Atlas whenever compilation emitted
        // any ordinary draw or mask work; pure supported Wavefront fills keep the
        // experimental fast path.
        if (wavefrontEnabled &&
            (_vectorIndicesList.Count > 0 ||
             _textVerticesList.Count > 0 ||
             _textureIndicesList.Count > 0 ||
             _drawCalls.Count > 0 ||
             _maskRenderPasses.Count > 0))
        {
            throw WavefrontFrameFallbackException.Instance;
        }

        if (HasRasterOperationDrawCall())
        {
            throw RasterOperationPresentationFallbackException.Instance;
        }

        if (_pathAtlas.CapacityExceeded ||
            _pathAtlas.Generation != pathAtlasGenerationAtCompilationStart)
        {
            throw PathAtlasCapacityExceededException.Instance;
        }

        GetRootRenderTargetSize(width, height, out uint renderWidth, out uint renderHeight);

        if (wavefrontEnabled)
        {
            PrepareWavefrontComposite(width, height, renderWidth, renderHeight);
        }

        long compileStopped =
            System.Diagnostics.Stopwatch.GetTimestamp();
        compileTimeMs = System.Diagnostics.Stopwatch.GetElapsedTime(
            compileStarted,
            compileStopped).TotalMilliseconds;
        uploadStarted = compileStopped;

        // Dynamic buffer writing will happen after uploads to keep logic clear

        // Upload CPU batches to dynamic GPU buffers
        if (reuseCompiledScene)
        {
            goto DynamicBufferUploadComplete;
        }

        if (_vectorVerticesList.Count > 0)
        {
            EnsureBufferSize(
                ref _vectorVertexBuffer,
                checked((ulong)_vectorVerticesList.Count * (uint)Marshal.SizeOf<VectorVertex>()),
                BufferUsage.Vertex);
            UploadIncrementalSceneBuffer(
                _vectorVertexBuffer,
                CollectionsMarshal.AsSpan(_vectorVerticesList),
                ref _vectorVertexUploadShadow);
        }
        if (_vectorIndicesList.Count > 0)
        {
            EnsureBufferSize(
                ref _vectorIndexBuffer,
                checked((ulong)_vectorIndicesList.Count * 4UL),
                BufferUsage.Index);
            UploadIncrementalSceneBuffer(
                _vectorIndexBuffer,
                CollectionsMarshal.AsSpan(_vectorIndicesList),
                ref _vectorIndexUploadShadow);
        }

        if (_textVerticesList.Count > 0)
        {
            EnsureBufferSize(
                ref _textVertexBuffer,
                checked((ulong)_textVerticesList.Count * (uint)Marshal.SizeOf<GlyphInstance>()),
                BufferUsage.Vertex);
            UploadIncrementalSceneBuffer(
                _textVertexBuffer,
                CollectionsMarshal.AsSpan(_textVerticesList),
                ref _textVertexUploadShadow);
        }

        if (_textureVerticesList.Count > 0)
        {
            EnsureBufferSize(
                ref _textureVertexBuffer,
                checked((ulong)_textureVerticesList.Count * (uint)Marshal.SizeOf<VectorVertex>()),
                BufferUsage.Vertex);
            UploadIncrementalSceneBuffer(
                _textureVertexBuffer,
                CollectionsMarshal.AsSpan(_textureVerticesList),
                ref _textureVertexUploadShadow);
        }
        if (_textureIndicesList.Count > 0)
        {
            EnsureBufferSize(
                ref _textureIndexBuffer,
                checked((ulong)_textureIndicesList.Count * 4UL),
                BufferUsage.Index);
            UploadIncrementalSceneBuffer(
                _textureIndexBuffer,
                CollectionsMarshal.AsSpan(_textureIndicesList),
                ref _textureIndexUploadShadow);
        }

DynamicBufferUploadComplete:
        if (reuseCompiledScene)
        {
            goto SceneStateUploadComplete;
        }

        // This is the same normalized viewport encoded by ApplyRenderPassViewport
        // for the root pass. Other uniform constructors remain uncertified.
        var rootViewport = NormalizeRenderTargetViewport(
            _explicitRenderTargetViewport ?? RenderTargetViewport.Full(renderWidth, renderHeight),
            renderWidth,
            renderHeight);
        // Upload unified projection and MVP matrices
        var uniformsData = new GpuUniforms
        {
            Projection = projection,
            Mvp = _hasGpuTransformsInFrame ? Matrix4x4.Identity : projection,
            View = _hasGpuTransformsInFrame ? _gpuTransformsCameraView : Matrix4x4.Identity,
            CanvasSize = new Vector2(renderWidth, renderHeight),
            DpiScale = _currentDpiScale,
            Pad0 = GlyphCoverageFramePolicy.GetRootCertificate(
                width, height, renderWidth, renderHeight,
                _currentDpiScale, Options.PrimarySampleCount, _hasGpuTransformsInFrame,
                projection,
                new Vector4(rootViewport.X, rootViewport.Y, rootViewport.Width, rootViewport.Height))
        };
        UploadIncrementalSceneBuffer(
            _uniformBuffer,
            new ReadOnlySpan<GpuUniforms>(&uniformsData, 1),
            ref _uniformUploadShadow);

        // Upload compiled active brushes to storage buffer
        EnsureSceneStateBufferCapacity();
        if (_activeBrushes.Count > 0)
        {
            UploadIncrementalSceneBuffer(
                _brushesStorageBuffer,
                CollectionsMarshal.AsSpan(_activeBrushes),
                ref _brushUploadShadow);
        }
        if (_activeTextStyles.Count > 0)
        {
            UploadIncrementalSceneBuffer(
                _textStylesStorageBuffer,
                CollectionsMarshal.AsSpan(_activeTextStyles),
                ref _textStyleUploadShadow);
        }
        if (_activeGradientStops.Count > 0)
        {
            UploadIncrementalSceneBuffer(
                _gradientStopsStorageBuffer,
                CollectionsMarshal.AsSpan(_activeGradientStops),
                ref _gradientStopUploadShadow);
        }
        UploadHintedGlyphPaints();

        // Rasterize all pending paths before starting the render pass.
        _pathAtlas.RasterizePendingPaths();

        // Embedded effect visuals can be owned only by a retained command and
        // have no parent chain. Retire entries that were not reached by this
        // compilation before deciding whether the new scene is cacheable.
        SweepUnusedEffectTextures(root, externalLayers, activeToolTip);
        SweepOwnedShaderTargets();
        CaptureCompiledScene(
            root,
            width,
            height,
            renderWidth,
            renderHeight,
            externalLayers,
            activeToolTip,
            hasDynamicDiagnostics);
        if (requiresSolidRoundedSpecializationRecompile)
        {
            _compiledSceneReusable = false;
            _compiledSceneCacheStateReason = "Solid rounded specialization changed";
        }

SceneStateUploadComplete:
        ReleaseIdleRasterPresentationTexture();
        RefreshAtlasBindGroupsIfNeeded();
        if (_compiledRenderBundle == null &&
            _compiledSceneReusable &&
            TryCreateCompiledRenderBundle(
                renderWidth,
                renderHeight,
                out var compiledRenderBundle))
        {
            _compiledRenderBundle = compiledRenderBundle;
            _compiledRenderBundleDrawCallCount = _drawCalls.Count;
            renderBundleRecorded = true;
        }
        long uploadStopped =
            System.Diagnostics.Stopwatch.GetTimestamp();
        uploadTimeMs = System.Diagnostics.Stopwatch.GetElapsedTime(
            uploadStarted,
            uploadStopped).TotalMilliseconds;
        passStarted = uploadStopped;

        // Recreate MSAA resources if needed (handles initialization and window resizing).
        // Single-sample compositors render directly into the acquired target and retain no
        // redundant full-window color texture.
        if (Options.PrimarySampleCount > 1 &&
            (_msaaTexture == null || _msaaWidth != renderWidth || _msaaHeight != renderHeight))
        {
            ReleaseMsaaResources();
            _retainedMsaaValid = false;
            _advancedBlendScratchTexture?.Dispose();
            _advancedBlendScratchTexture = null;
            _advancedBlendSourceTexture?.Dispose();
            _advancedBlendSourceTexture = null;
            CreateMsaaResources(renderWidth, renderHeight);
        }

        // Let extensions encode retained GPU preparation before a compositor
        // render pass exists. The transient draw-call substitutions are
        // restored in the frame finally block so compiled-scene replay keeps
        // its original command state.
        preparedExtensionDrawCallRestoreStart =
            PrepareExtensionDrawCalls(isOffscreen: false);

        changedAreaPlan = BeginChangedAreaFrame(
            width,
            height,
            renderWidth,
            renderHeight,
            targetView,
            wavefrontEnabled);
        Vector4 workingClearColor = ConvertColorToWorkingSpace(ClearColor);
        if (changedAreaPlan.Mode == ChangedAreaMode.Partial)
        {
            PrepareChangedAreaClearQuad(width, height, workingClearColor);
        }

        // 5. WebGPU Command Encoder and Render Pass Execution
        encoder = CreateCommandEncoder("Compositor Command Encoder\0"u8);
        EncodePendingSceneUploads(encoder);

        // Run mask render passes first!
        ExecuteMaskRenderPasses(encoder);

        bool loadForChangedArea = changedAreaPlan.Mode == ChangedAreaMode.Partial;
        keepPrimaryMsaa = (_retainPrimaryMsaaTarget || changedAreaPlan.TrackHistory) &&
            Options.PrimarySampleCount > 1 &&
            _msaaTextureView != null &&
            !(wavefrontEnabled && _wavefrontColorTexture != null);
        bool canLoadPrimaryMsaa = keepPrimaryMsaa &&
            _retainedMsaaValid &&
            (PreserveTarget || loadForChangedArea);
        if (!keepPrimaryMsaa)
        {
            _retainedMsaaValid = false;
        }

        var bgColor = workingClearColor;
        if (changedAreaPlan.Mode != ChangedAreaMode.Unchanged)
        {
        var colorAttachment = new RenderPassColorAttachment
        {
            View = Options.PrimarySampleCount > 1
                ? _msaaTextureView
                : wavefrontEnabled && _wavefrontColorTexture != null
                    ? _wavefrontColorTexture.ViewPtr
                    : targetView,
            ResolveTarget = Options.PrimarySampleCount > 1 && !_suppressPrimaryMsaaResolve
                ? wavefrontEnabled && _wavefrontColorTexture != null
                    ? _wavefrontColorTexture.ViewPtr
                    : targetView
                : null,
            LoadOp = (canLoadPrimaryMsaa ||
                ((PreserveTarget || loadForChangedArea) && Options.PrimarySampleCount <= 1 && !(wavefrontEnabled && _wavefrontColorTexture != null)))
                ? LoadOp.Load
                : LoadOp.Clear,
            StoreOp = Options.PrimarySampleCount > 1 && !keepPrimaryMsaa ? StoreOp.Discard : StoreOp.Store,
            ClearValue = new Color { R = bgColor.X, G = bgColor.Y, B = bgColor.Z, A = bgColor.W }
        };

        var passDesc = new RenderPassDescriptor
        {
            ColorAttachmentCount = 1,
            ColorAttachments = &colorAttachment,
            DepthStencilAttachment = null
        };

        var pass = _context.Api.CommandEncoderBeginRenderPass(encoder, &passDesc);
        ApplyRenderPassViewport(pass, renderWidth, renderHeight, useRenderTargetViewport: true);

        if (loadForChangedArea)
        {
            EncodeChangedAreaClearQuad(pass, in changedAreaPlan);
        }

        DrawCallType? currentType = null;
        GpuBlendMode? currentBlendMode = null;
        BindGroup* currentMaskBindGroup = null;
        bool? currentPipelineHasMask = null;
        byte? currentVectorPipelineKind = null;
        RenderPipeline* currentTexturePipeline = null;

        var drawCallCount = _drawCalls.Count;
        Rect? changedAreaClipOverride = loadForChangedArea ? changedAreaPlan.LogicalRect : null;
        if (_compiledRenderBundle != null && !DamageRect.HasValue && !loadForChangedArea)
        {
            _context.Api.RenderPassEncoderSetScissorRect(
                pass,
                CurrentCanvasPixelXUInt,
                CurrentCanvasPixelYUInt,
                CurrentCanvasPixelWidthUInt,
                CurrentCanvasPixelHeightUInt);
            var bundle = _compiledRenderBundle;
            ((IWebGpuRenderBundleApi)_context.Api)
                .RenderPassEncoderExecuteBundles(pass, 1, &bundle);
        }
        else
        {
            for (var drawCallIndex = 0; drawCallIndex < drawCallCount; drawCallIndex++)
            {
                if (loadForChangedArea && !ShouldDrawCallForChangedArea(drawCallIndex, in changedAreaPlan))
                {
                    continue;
                }

                var dc = _drawCalls[drawCallIndex];
                if (!ApplyDrawCallScissor(pass, dc, useRenderTargetViewport: true, changedAreaClipOverride))
                {
                    continue;
                }

                if (dc.Type == DrawCallType.Vector)
                {
                var hasMask = HasMask(dc);
                var vectorPipelineKind = GetVectorPipelineKind(dc);
                var activePipeline = GetVectorPipeline(
                    dc,
                    isOffscreen: false,
                    hasMask: hasMask);
                var maskBindGroup = GetDrawCallMaskBindGroup(dc, isOffscreen: false);

                if (currentType != DrawCallType.Vector ||
                    currentBlendMode != dc.BlendMode ||
                    currentPipelineHasMask != hasMask ||
                    currentVectorPipelineKind != vectorPipelineKind)
                {
                    _context.Api.RenderPassEncoderSetPipeline(pass, activePipeline);
                    fixed (BindGroup** pGrp = &_vectorUniformBindGroup)
                    {
                        _context.Api.RenderPassEncoderSetBindGroup(pass, 0, *pGrp, 0, null);
                    }
                    fixed (BindGroup** pPathAtlas = &_pathAtlasBindGroup)
                    {
                        _context.Api.RenderPassEncoderSetBindGroup(pass, 1, *pPathAtlas, 0, null);
                    }
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    if (currentType != DrawCallType.Vector)
                    {
                        var buffer = _vectorVertexBuffer.BufferPtr;
                        _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, 0, _vectorVertexBuffer.Size);
                        _context.Api.RenderPassEncoderSetIndexBuffer(pass, _vectorIndexBuffer.BufferPtr, IndexFormat.Uint32, 0, _vectorIndexBuffer.Size);
                    }
                    currentType = DrawCallType.Vector;
                    currentBlendMode = dc.BlendMode;
                    currentMaskBindGroup = maskBindGroup;
                    currentPipelineHasMask = hasMask;
                    currentVectorPipelineKind = vectorPipelineKind;
                    currentTexturePipeline = null;
                }
                else if (currentMaskBindGroup != maskBindGroup)
                {
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    currentMaskBindGroup = maskBindGroup;
                }

                _context.Api.RenderPassEncoderDrawIndexed(pass, dc.IndexCount, 1, dc.IndexStart, 0, 0);
            }
            else if (dc.Type == DrawCallType.Text)
            {
                var hasMask = HasMask(dc);
                var activePipeline = GetPipeline(
                    dc.Type,
                    dc.BlendMode,
                    isOffscreen: false,
                    hasMask: hasMask);
                var maskBindGroup = GetDrawCallMaskBindGroup(dc, isOffscreen: false);

                if (currentType != DrawCallType.Text ||
                    currentBlendMode != dc.BlendMode ||
                    currentPipelineHasMask != hasMask)
                {
                    _context.Api.RenderPassEncoderSetPipeline(pass, activePipeline);
                    fixed (BindGroup** pGrp = &_textUniformBindGroup)
                    {
                        _context.Api.RenderPassEncoderSetBindGroup(pass, 0, *pGrp, 0, null);
                    }
                    fixed (BindGroup** pAtlas = &_atlasBindGroup)
                    {
                        _context.Api.RenderPassEncoderSetBindGroup(pass, 1, *pAtlas, 0, null);
                    }
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    currentType = DrawCallType.Text;
                    currentBlendMode = dc.BlendMode;
                    currentMaskBindGroup = maskBindGroup;
                    currentPipelineHasMask = hasMask;
                }
                else if (currentMaskBindGroup != maskBindGroup)
                {
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    currentMaskBindGroup = maskBindGroup;
                }

                var buffer = _textVertexBuffer.BufferPtr;
                var textVertexOffset = (ulong)dc.IndexStart * GlyphInstanceStride;
                var textVertexSize = (ulong)dc.IndexCount * GlyphInstanceStride;
                _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, textVertexOffset, textVertexSize);
                _context.Api.RenderPassEncoderDraw(pass, 6, dc.IndexCount, 0, 0);
            }
            else if (dc.Type == DrawCallType.HintedGlyphPaint)
            {
                EncodeHintedGlyphPaint(pass, dc, isOffscreen: false, _hintedGlyphPaintUniformBindGroup,
                    GetDrawCallMaskBindGroup(dc, isOffscreen: false));
                currentType = DrawCallType.HintedGlyphPaint;
                currentMaskBindGroup = null;
                currentPipelineHasMask = null;
            }
            else if (dc.Type == DrawCallType.Texture && IsTextureBindable(dc.Texture))
            {
                var texture = dc.Texture!;
                var hasMask = HasMask(dc);
                var activePipeline = GetPipeline(
                    dc.Type,
                    dc.BlendMode,
                    isOffscreen: false,
                    textureAlphaMode: dc.TextureAlphaMode,
                    hasMask: hasMask);
                var maskBindGroup = GetDrawCallMaskBindGroup(dc, isOffscreen: false);

                if (currentType != DrawCallType.Texture || currentTexturePipeline != activePipeline)
                {
                    _context.Api.RenderPassEncoderSetPipeline(pass, activePipeline);
                    if (currentType != DrawCallType.Texture)
                    {
                        fixed (BindGroup** pGrp = &_textureUniformBindGroup)
                        {
                            _context.Api.RenderPassEncoderSetBindGroup(pass, 0, *pGrp, 0, null);
                        }
                        var buffer = _textureVertexBuffer.BufferPtr;
                        _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, 0, _textureVertexBuffer.Size);
                        _context.Api.RenderPassEncoderSetIndexBuffer(pass, _textureIndexBuffer.BufferPtr, IndexFormat.Uint32, 0, _textureIndexBuffer.Size);
                    }
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    currentMaskBindGroup = maskBindGroup;
                    currentType = DrawCallType.Texture;
                    currentBlendMode = dc.BlendMode;
                    currentPipelineHasMask = hasMask;
                    currentTexturePipeline = activePipeline;
                }
                else if (currentMaskBindGroup != maskBindGroup)
                {
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    currentMaskBindGroup = maskBindGroup;
                }

                var cachedBg = GetOrCreatePersistentTextureBindGroup(
                    texture,
                    isOffscreen: false,
                    dc.TextureSamplingMode,
                    dc.TextureMaxAnisotropy,
                    dc.TextureAddressModeU,
                    dc.TextureAddressModeV,
                    _textureBindGroupLayout);

                var bindGroup = (BindGroup*)cachedBg.BindGroupPtr;
                _context.Api.RenderPassEncoderSetBindGroup(pass, 1, bindGroup, 0, null);
                _context.Api.RenderPassEncoderDrawIndexed(pass, dc.IndexCount, 1, dc.IndexStart, 0, 0);
            }
            else if (dc.Type == DrawCallType.StaticDxf && dc.StaticBuffer != null)
            {
                DrawStaticDxfBuffer(
                    pass,
                    dc.StaticBuffer,
                    dc.Transform,
                    isOffscreen: false,
                    dc.MaskTexture,
                    dc.MaskBindGroupOverride,
                    dc.BlendMode);
                currentType = DrawCallType.StaticDxf;
            }
            else if (dc.Type == DrawCallType.ChartLine)
            {
                RenderChartLine(pass, dc, isOffscreen: false);
                currentType = DrawCallType.ChartLine;
            }
            else if (dc.Type == DrawCallType.ChartScatter)
            {
                RenderChartScatter(pass, dc, isOffscreen: false);
                currentType = DrawCallType.ChartScatter;
            }
            else if (dc.Type == DrawCallType.Extension)
            {
                var pipeline = GetExtension(dc.ExtensionId);
                if (pipeline != null)
                {
                    if (pipeline is ProGPU.Scene.Extensions.SplineExtensionPipeline)
                    {
                        var hasMask = HasMask(dc);
                        var maskBindGroup = GetDrawCallMaskBindGroup(dc, isOffscreen: false);
                        var selectedVectorPipeline = currentType != DrawCallType.Vector ||
                            currentBlendMode != dc.BlendMode ||
                            currentPipelineHasMask != hasMask ||
                            currentVectorPipelineKind != 0;
                        if (selectedVectorPipeline)
                        {
                            var splinePipeline = GetPipeline(
                                DrawCallType.Vector,
                                dc.BlendMode,
                                isOffscreen: false,
                                hasMask: hasMask);
                            _context.Api.RenderPassEncoderSetPipeline(pass, splinePipeline);
                            fixed (BindGroup** pGrp = &_vectorUniformBindGroup)
                            {
                                _context.Api.RenderPassEncoderSetBindGroup(pass, 0, *pGrp, 0, null);
                            }
                            fixed (BindGroup** pPathAtlas = &_pathAtlasBindGroup)
                            {
                                _context.Api.RenderPassEncoderSetBindGroup(pass, 1, *pPathAtlas, 0, null);
                            }
                            _context.Api.RenderPassEncoderSetVertexBuffer(
                                pass,
                                0,
                                _vectorVertexBuffer.BufferPtr,
                                0,
                                _vectorVertexBuffer.Size);
                            _context.Api.RenderPassEncoderSetIndexBuffer(
                                pass,
                                _vectorIndexBuffer.BufferPtr,
                                IndexFormat.Uint32,
                                0,
                                _vectorIndexBuffer.Size);
                            currentType = DrawCallType.Vector;
                            currentBlendMode = dc.BlendMode;
                            currentPipelineHasMask = hasMask;
                            currentVectorPipelineKind = 0;
                        }

                        if (selectedVectorPipeline || currentMaskBindGroup != maskBindGroup)
                        {
                            _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                            currentMaskBindGroup = maskBindGroup;
                        }

                        if (dc.PointBufferCount > 0)
                        {
                            _context.Api.RenderPassEncoderDrawIndexed(pass, (uint)dc.PointBufferCount, 1, (uint)dc.PointBufferOffset, 0, 0);
                        }
                    }
                    else
                    {
                        var localDc = dc;
                        pipeline.Render(this, pass, isOffscreen: false, in localDc);
                        currentType = DrawCallType.Extension;
                    }
                }
                }
            }
        }

        _context.Api.RenderPassEncoderEnd(pass);
        _context.Api.RenderPassEncoderRelease(pass);
        }

        if (wavefrontEnabled &&
            _wavefrontEngine != null &&
            _wavefrontColorTexture != null &&
            _wavefrontQuadVertexBuffer != null &&
            _wavefrontQuadIndexBuffer != null &&
            _wavefrontTextureBindGroup != null)
        {
            _wavefrontEngine.EndFrame(encoder, _wavefrontColorTexture, _currentDpiScale);

            var finalAttachment = new RenderPassColorAttachment
            {
                View = targetView,
                ResolveTarget = null,
                LoadOp = LoadOp.Clear,
                StoreOp = StoreOp.Store,
                ClearValue = new Color { R = bgColor.X, G = bgColor.Y, B = bgColor.Z, A = bgColor.W }
            };
            var finalPassDescriptor = new RenderPassDescriptor
            {
                ColorAttachmentCount = 1,
                ColorAttachments = &finalAttachment,
                DepthStencilAttachment = null
            };
            var finalPass = _context.Api.CommandEncoderBeginRenderPass(encoder, &finalPassDescriptor);
            ApplyRenderPassViewport(finalPass, renderWidth, renderHeight, useRenderTargetViewport: true);
            var finalPipeline = GetPipeline(
                DrawCallType.Texture,
                GpuBlendMode.SrcOver,
                isOffscreen: true,
                hasMask: false);
            _context.Api.RenderPassEncoderSetPipeline(finalPass, finalPipeline);
            _context.Api.RenderPassEncoderSetBindGroup(finalPass, 0, _textureUniformBindGroupOffscreen, 0, null);
            _context.Api.RenderPassEncoderSetBindGroup(finalPass, 1, _wavefrontTextureBindGroup, 0, null);
            _context.Api.RenderPassEncoderSetBindGroup(finalPass, 2, _dummyMaskBindGroupOffscreen, 0, null);
            _context.Api.RenderPassEncoderSetVertexBuffer(
                finalPass,
                0,
                _wavefrontQuadVertexBuffer.BufferPtr,
                0,
                _wavefrontQuadVertexBuffer.Size);
            _context.Api.RenderPassEncoderSetIndexBuffer(
                finalPass,
                _wavefrontQuadIndexBuffer.BufferPtr,
                IndexFormat.Uint32,
                0,
                _wavefrontQuadIndexBuffer.Size);
            _context.Api.RenderPassEncoderDrawIndexed(finalPass, 6, 1, 0, 0, 0);
            _context.Api.RenderPassEncoderEnd(finalPass);
            _context.Api.RenderPassEncoderRelease(finalPass);
        }
        }
        finally
        {
            RestorePreparedExtensionDrawCalls(
                preparedExtensionDrawCallRestoreStart);
            preparedExtensionDrawCallRestoreStart = -1;
            if (glyphBatchActive)
            {
                glyphBatchActive = false;
                _atlas.EndBatch();
            }
            EndExtensionFrame(extensionFrame);
        }

        // Submit to queue
        var cmdBuffer = FinishCommandEncoder(
            encoder,
            "Compositor Command Buffer\0"u8);

        _context.Submit(1, &cmdBuffer);
        if (keepPrimaryMsaa && !_context.IsDeviceLost)
        {
            _retainedMsaaValid = true;
        }
        CommitChangedAreaFrame(in changedAreaPlan);
        RecallSubmittedSceneUpload();

        _context.Api.CommandBufferRelease(cmdBuffer);
        _context.Api.CommandEncoderRelease(encoder);

        ReturnPendingMaskTexturesToPool();

        _frameNumber++;
        _totalTime += 1f / 60f;
        EvictUnusedBindGroups();
        SweepUnusedLayerTextures(root, externalLayers, activeToolTip);
        SweepAutoLayerCache(root, externalLayers, activeToolTip);
        _activeLayerTextureOwners.Clear();

        long passStopped =
            System.Diagnostics.Stopwatch.GetTimestamp();
        double passTimeMs =
            System.Diagnostics.Stopwatch.GetElapsedTime(
                passStarted,
                passStopped).TotalMilliseconds;
        double totalTimeMs =
            System.Diagnostics.Stopwatch.GetElapsedTime(
                totalStarted,
                passStopped).TotalMilliseconds;

        Metrics = new CompositorMetrics
        {
            FrameTimeMs = totalTimeMs,
            VisualTreeCompileTimeMs = compileTimeMs,
            GpuUploadTimeMs = uploadTimeMs,
            RenderPassTimeMs = passTimeMs,
            RenderTargetWidth = _explicitRenderTargetWidth ?? width,
            RenderTargetHeight = _explicitRenderTargetHeight ?? height,
            DpiScale = _currentDpiScale,
            DrawCallsCount = _drawCalls.Count,
            VectorVerticesCount = _vectorVerticesList.Count,
            VectorIndicesCount = _vectorIndicesList.Count,
            TextVerticesCount = _textVerticesList.Count,
            ActiveTextStyleCount = _activeTextStyles.Count,
            LegacyTextVertexCount = _legacyTextVertexCount,
            PathAtlasCachedCount = _pathAtlas.CachedPathCount,
            PathAtlasCpuCacheBytes = _pathAtlas.CompiledPathCacheBytes,
            GlyphAtlasTextureBytes = (ulong)_atlas.AtlasSize * _atlas.AtlasSize,
            ColorGlyphAtlasTextureBytes =
                (ulong)_atlas.ColorAtlasSize * _atlas.ColorAtlasSize * 4UL,
            GlyphUniformStagingBytes = _atlas.UniformStagingBytes,
            GlyphUniformUploadBytes = _atlas.UniformUploadBytes,
            GlyphCoverageStagingBytes = _atlas.CoverageStagingBytes,
            GlyphOutlineGpuBytes = _atlas.AllocatedGpuOutlineBytes,
            PathAtlasTextureBytes = _pathAtlas.PersistentTextureBytes,
            PathAtlasCurrentFramePathCount = _pathAtlas.CurrentFramePathCount,
            PathAtlasCurrentFrameCoverageBytes = _pathAtlas.CurrentFrameCoverageBytes,
            PathAtlasCachedCoverageBytes = _pathAtlas.CachedCoverageBytes,
            PathAtlasCachedPaddedCoverageBytes = _pathAtlas.CachedPaddedCoverageBytes,
            PathAtlasGrowthCount = _pathAtlas.AtlasGrowthCount,
            PathAtlasAvoidedGrowthCount = _pathAtlas.AtlasAvoidedGrowthCount,
            PathAtlasShrinkCount = _pathAtlas.AtlasShrinkCount,
            PathAtlasFramesSinceResize = _pathAtlas.FramesSinceAtlasResize,
            SceneBufferBytes = PersistentSceneBufferBytes,
            BrushStorageBufferBytes = _brushesStorageBuffer.AllocatedSize,
            TextStyleStorageBufferBytes =
                _textStylesStorageBuffer.AllocatedSize,
            GradientStopStorageBufferBytes = _gradientStopsStorageBuffer.AllocatedSize,
            EffectParameterBufferBytes = _compute.PersistentEffectParameterBufferBytes,
            PathRasterStagingBytes = _pathAtlas.LastRasterStagingBytes,
            PathPeakRasterStagingBytes = _pathAtlas.PeakRasterStagingBytes,
            PathPeakRasterWidth = _pathAtlas.PeakRasterWidth,
            PathPeakRasterHeight = _pathAtlas.PeakRasterHeight,
            GlyphAtlasSize = _atlas.AtlasSize,
            GlyphAtlasMaximumSize = _atlas.MaxAtlasSize,
            ColorGlyphAtlasSize = _atlas.ColorAtlasSize,
            ColorGlyphAtlasMaximumSize = _atlas.MaxColorAtlasSize,
            PathAtlasSize = _pathAtlas.AtlasSize,
            PathAtlasWidth = _pathAtlas.AtlasWidth,
            PathAtlasHeight = _pathAtlas.AtlasHeight,
            PathAtlasMaximumSize = _pathAtlas.MaxAtlasSize,
            GlyphOutlineCompiledCount = _atlas.CompiledGpuGlyphCount,
            GlyphOutlineRecordCapacity = _atlas.AllocatedGpuGlyphRecordCapacity,
            GlyphOutlineSegmentCount = _atlas.CompiledGpuSegmentCount,
            GlyphOutlineSegmentCapacity = _atlas.AllocatedGpuSegmentCapacity,
            GlyphOutlineUploadWrites = _atlas.OutlineUploadWriteCount,
            GlyphUniformUploadWrites = _atlas.UniformUploadWriteCount,
            GlyphRasterBatchSubmissions = _atlas.RasterBatchSubmissionCount,
            GlyphRasterBindGroupCreations = _atlas.RasterBindGroupCreationCount,
            GlyphRasterComputePasses = _atlas.RasterComputePassCount,
            GlyphLastBatchNewGlyphCount = _atlas.LastBatchNewGlyphCount,
            ActiveBrushCount = _activeBrushes.Count,
            ActiveGradientStopCount = _activeGradientStops.Count,
            EffectShaderCount = _compute.CachedEffectShaderCount,
            EffectPipelineCount = _compute.CachedEffectPipelineCount,
            SceneShaderCount = _pipelineCache.ShaderCount,
            SceneRenderPipelineCount = _pipelineCache.RenderPipelineCount,
            SceneComputePipelineCount = _pipelineCache.ComputePipelineCount,
            BaseBindGroupLayoutCount = 8,
            BasePipelineLayoutCount = 4,
            BaseBindGroupCount = 6,
            PersistentTextureBindGroupCount = _persistentTextureBindGroups.Count,
            MaskBindGroupCount = _maskBindGroups.Count,
            AnalyticMaskBindGroupCount =
                _analyticMaskResourcePool.Count +
                _analyticMasksToReturnToPool.Count +
                _compiledSceneAnalyticMaskResources.Count,
            MaskRenderBindGroupCount = CountMaskRenderBindGroups(),
            MaskTexturePoolCount = _maskTexturePool.Count,
            MaskTextureRetentionLimit = _maskTextureRetentionLimit,
            MaskTexturePeakDemand = _peakMaskTextureDemand,
            AffineRectangleMaskPeakDemand =
                _peakAffineRectangleMaskDemand,
            RoundedGeometryMaskPeakDemand = _peakRoundedGeometryMaskDemand,
            NonAxisAlignedCanonicalGeometryMaskPeakDemand =
                _peakNonAxisAlignedCanonicalGeometryMaskDemand,
            GeneralGeometryMaskPeakDemand = _peakGeneralGeometryMaskDemand,
            OpacityMaskPeakDemand = _peakOpacityMaskDemand,
            CanonicalGeometryMaskMinimumOffAxis =
                float.IsFinite(_minimumCanonicalGeometryMaskOffAxis)
                    ? _minimumCanonicalGeometryMaskOffAxis
                    : 0f,
            CanonicalGeometryMaskMaximumOffAxis =
                _maximumCanonicalGeometryMaskOffAxis,
            MaskTexturePoolBytes = GetMaskTexturePoolBytes(),
            MaskRenderScratchTextureBytes = GetMaskRenderScratchTextureBytes(),
            MaskRenderPassCount = _lastMaskRenderPassCount,
            MaskRenderDrawCallCount = _lastMaskRenderDrawCallCount,
            MaskCopyBytes = _lastMaskCopyBytes,
            EffectTextureBytes = GetEffectTextureBytes(),
            LayerTextureBytes = GetLayerTextureBytes(),
            AdvancedBlendScratchTextureBytes = GetTextureBytes(_advancedBlendScratchTexture),
            AdvancedBlendSourceTextureBytes = GetTextureBytes(_advancedBlendSourceTexture),
            AdvancedBlendTextureBytes = GetAdvancedBlendTextureBytes(),
            RasterPresentationTextureBytes = GetTextureBytes(_rasterPresentationTexture),
            WavefrontTextureBytes = GetTextureBytes(_wavefrontColorTexture),
            MsaaTextureBytes = GetMsaaTextureBytes(),
            TrackedIntermediateTextureBytes = GetTrackedIntermediateTextureBytes(),
            RetainedCompositionPictureCount =
                _retainedCompositionPictures.Count,
            RetainedCompositionPictureHits =
                _retainedCompositionPictureHits,
            RetainedCompositionPictureMisses =
                _retainedCompositionPictureMisses,
            RetainedCompositionPictureCompilations =
                _retainedCompositionPictureCompilations,
            IncrementalScenePageCount = _incrementalScenePages.Count,
            IncrementalScenePageHits = _incrementalScenePageHits,
            IncrementalScenePageMisses = _incrementalScenePageMisses,
            IncrementalScenePageCompilations =
                _incrementalScenePageCompilations,
            IncrementalScenePageReusedArrays =
                _incrementalScenePageReusedArrays,
            IncrementalScenePageBytes = _incrementalScenePageBytes,
            IncrementalScenePageRejectReason =
                _incrementalScenePageRejectReason,
            IncrementalScenePageMissReason =
                _incrementalScenePageMissReason,
            IncrementalSceneUploadPageWrites =
                _incrementalSceneUploadPageWrites,
            IncrementalSceneUploadBytes =
                _incrementalSceneUploadBytes,
            IncrementalSceneUploadShadowBytes =
                _incrementalSceneUploadShadowBytes,
            IncrementalSceneVectorVertexUploadBytes =
                _incrementalSceneVectorVertexUploadBytes,
            IncrementalSceneVectorIndexUploadBytes =
                _incrementalSceneVectorIndexUploadBytes,
            IncrementalSceneTextVertexUploadBytes =
                _incrementalSceneTextVertexUploadBytes,
            IncrementalSceneTextureVertexUploadBytes =
                _incrementalSceneTextureVertexUploadBytes,
            IncrementalSceneTextureIndexUploadBytes =
                _incrementalSceneTextureIndexUploadBytes,
            IncrementalSceneBrushUploadBytes =
                _incrementalSceneBrushUploadBytes,
            IncrementalSceneTextStyleUploadBytes =
                _incrementalSceneTextStyleUploadBytes,
            IncrementalSceneGradientStopUploadBytes =
                _incrementalSceneGradientStopUploadBytes,
            SceneUploadBatchCount = _sceneUploadBatchCount,
            SceneUploadCopyCount = _sceneUploadCopyCount,
            SceneUploadArenaBytes =
                (_sceneMappedUploadRing?.AllocatedBytes ?? 0UL) +
                (_sceneUploadStagingBuffer?.AllocatedSize ?? 0U),
            SceneCacheHit = reuseCompiledScene,
            RenderBundleCacheHit = reuseCompiledScene &&
                _compiledRenderBundle != null,
            RenderBundleRecorded = renderBundleRecorded,
            RenderBundleDrawCallCount =
                _compiledRenderBundleDrawCallCount,
            GpuHitTestingEnabled = Options.EnableGpuHitTesting,
            SceneCacheMissReason = reuseCompiledScene ? null : _currentSceneCacheMissReason
        };
    }

    private void EvictUnusedBindGroups()
    {
        lock (_persistentTextureBindGroups)
        {
            TextureCacheKey[]? keysToRemove = null;
            int keysToRemoveCount = 0;
            try
            {
                var bindGroupEnumerator = _persistentTextureBindGroups.GetEnumerator();
                while (bindGroupEnumerator.MoveNext())
                {
                    var kvp = bindGroupEnumerator.Current;
                    if (_frameNumber - kvp.Value.LastUsedFrame > 60)
                    {
                        QueueBindGroupRelease(kvp.Value.BindGroupPtr);
                        AddRemovalItem(ref keysToRemove, ref keysToRemoveCount, _persistentTextureBindGroups.Count, kvp.Key);
                    }
                }

                for (int i = 0; i < keysToRemoveCount; i++)
                {
                    _persistentTextureBindGroups.Remove(keysToRemove![i]);
                }
            }
            finally
            {
                ReturnRemovalBuffer(keysToRemove, keysToRemoveCount);
            }
        }
    }

    private void GetRootRenderTargetSize(uint width, uint height, out uint renderWidth, out uint renderHeight)
    {
        renderWidth = _explicitRenderTargetWidth ?? width;
        renderHeight = _explicitRenderTargetHeight ?? height;
        if (!_explicitRenderTargetWidth.HasValue &&
            _context.Window != null &&
            width == (uint)_context.Window.Size.X &&
            height == (uint)_context.Window.Size.Y)
        {
            renderWidth = (uint)_context.Window.FramebufferSize.X;
            renderHeight = (uint)_context.Window.FramebufferSize.Y;
        }
    }

    private bool CanReuseCompiledScene(
        Visual root,
        uint width,
        uint height,
        IReadOnlyList<Visual>? externalLayers,
        Visual? activeToolTip,
        bool hasDynamicDiagnostics)
    {
        _currentSceneCacheMissReason = null;
        if (!Options.EnableCompiledSceneCache) return MissCompiledSceneCache("Compiled scene cache disabled");
        if (_activeMultiDamageRectCount > 1) return MissCompiledSceneCache("Multi-rect partial damage active");
        if (!_compiledSceneReusable) return MissCompiledSceneCache(_compiledSceneCacheStateReason);
        if (hasDynamicDiagnostics) return MissCompiledSceneCache("Dynamic diagnostics active");
        if (!ReferenceEquals(_compiledSceneRoot, root)) return MissCompiledSceneCache("Root changed");
        if (_compiledSceneRootVersion != root.ChangeVersion) return MissCompiledSceneCache("Root version changed");
        if (_compiledSceneColorManagementVersion != _colorManagementVersion) return MissCompiledSceneCache("Color management changed");
        if (_compiledSceneWidth != width || _compiledSceneHeight != height)
            return MissCompiledSceneCache("Logical target changed");
        GetRootRenderTargetSize(width, height, out uint renderWidth, out uint renderHeight);
        if (_compiledScenePhysicalWidth != renderWidth || _compiledScenePhysicalHeight != renderHeight)
            return MissCompiledSceneCache("Framebuffer target changed");
        if (_compiledSceneRenderTargetWidth != _explicitRenderTargetWidth ||
            _compiledSceneRenderTargetHeight != _explicitRenderTargetHeight ||
            _compiledSceneRenderTargetViewport != _explicitRenderTargetViewport ||
            _compiledSceneDpiScale != _currentDpiScale)
            return MissCompiledSceneCache("Physical target changed");
        if (_compiledSceneGlyphAtlasGeneration != _atlas.Generation)
            return MissCompiledSceneCache("Glyph atlas changed");
        if (_compiledScenePathAtlasGeneration != _pathAtlas.Generation)
            return MissCompiledSceneCache("Path atlas changed");
        if (!ReferenceEquals(_compiledSceneToolTip, activeToolTip) ||
            (activeToolTip != null && _compiledSceneToolTipVersion != activeToolTip.ChangeVersion))
            return MissCompiledSceneCache("Tooltip changed");

        int externalLayerCount = externalLayers?.Count ?? 0;
        if (_compiledExternalLayers.Count != externalLayerCount)
        {
            return MissCompiledSceneCache("External layer count changed");
        }

        for (int i = 0; i < externalLayerCount; i++)
        {
            var layer = externalLayers![i];
            var compiled = _compiledExternalLayers[i];
            if (!ReferenceEquals(compiled.Visual, layer) || compiled.ChangeVersion != layer.ChangeVersion)
            {
                return MissCompiledSceneCache("External layer changed");
            }
        }

        for (int i = 0; i < _compiledEmbeddedVisuals.Count; i++)
        {
            var compiled = _compiledEmbeddedVisuals[i];
            if (compiled.ChangeVersion != compiled.Visual.ChangeVersion)
            {
                return MissCompiledSceneCache("Embedded visual changed");
            }
        }

        for (int i = 0; i < _compiledLayerOwners.Count; i++)
        {
            var compiled = _compiledLayerOwners[i];
            if (!compiled.Visual.CacheAsLayer ||
                !compiled.Visual.IsVisible ||
                compiled.Visual.IsDirty ||
                compiled.Texture.IsDisposed ||
                !ReferenceEquals(compiled.Visual.LayerTexture, compiled.Texture))
            {
                return MissCompiledSceneCache("Cached layer changed");
            }
        }

        for (int i = 0; i < _compiledEffectOwners.Count; i++)
        {
            var compiled = _compiledEffectOwners[i];
            if (!ReferenceEquals(compiled.Visual.Effect, compiled.Effect) ||
                compiled.Effect.GetRenderCacheKey() != compiled.CacheKey ||
                compiled.Textures.Source.IsDisposed ||
                !_effectTextures.TryGetValue(compiled.Visual, out var textures) ||
                !ReferenceEquals(compiled.Textures, textures))
            {
                return MissCompiledSceneCache("Effect changed");
            }
        }

        return true;
    }

    private bool MissCompiledSceneCache(string reason)
    {
        _currentSceneCacheMissReason = reason;
        return false;
    }

    internal void InvalidateCompiledScene(string reason)
    {
        _compiledSceneReusable = false;
        _compiledSceneCacheStateReason = reason;
    }

    private void CaptureCompiledScene(
        Visual root,
        uint width,
        uint height,
        uint physicalWidth,
        uint physicalHeight,
        IReadOnlyList<Visual>? externalLayers,
        Visual? activeToolTip,
        bool hasDynamicDiagnostics)
    {
        _compiledSceneCacheStateReason =
            !Options.EnableCompiledSceneCache ? "Compiled scene cache disabled" :
            hasDynamicDiagnostics ? "Dynamic diagnostics active" :
            DamageRect.HasValue ? "Damage rect active" :
            _compiledSceneContainsDrawingVisual ? "Drawing visuals active" :
            _maskRenderPasses.Count != 0 ? "Mask render passes active" :
            string.Empty;
        _compiledSceneReusable = _compiledSceneCacheStateReason.Length == 0;

        if (!_compiledSceneReusable)
        {
            _compiledExternalLayers.Clear();
            _compiledEmbeddedVisuals.Clear();
            _compiledLayerOwners.Clear();
            _compiledEffectOwners.Clear();
            return;
        }

        _compiledSceneAnalyticMaskResources.AddRange(
            _analyticMasksToReturnToPool);
        _analyticMasksToReturnToPool.Clear();
        _compiledSceneRetainedResources.AddRange(
            _frameRetainedResources);
        _frameRetainedResources.Clear();

        _compiledSceneRoot = root;
        _compiledSceneRootVersion = root.ChangeVersion;
        _compiledSceneColorManagementVersion = _colorManagementVersion;
        _compiledSceneWidth = width;
        _compiledSceneHeight = height;
        _compiledSceneRenderTargetWidth = _explicitRenderTargetWidth;
        _compiledSceneRenderTargetHeight = _explicitRenderTargetHeight;
        _compiledScenePhysicalWidth = physicalWidth;
        _compiledScenePhysicalHeight = physicalHeight;
        _compiledSceneRenderTargetViewport = _explicitRenderTargetViewport;
        _compiledSceneDpiScale = _currentDpiScale;
        _compiledSceneToolTip = activeToolTip;
        _compiledSceneToolTipVersion = activeToolTip?.ChangeVersion ?? 0;
        _compiledSceneGlyphAtlasGeneration = _atlas.Generation;
        _compiledScenePathAtlasGeneration = _pathAtlas.Generation;
        _compiledSceneHasGpuTransforms = _hasGpuTransformsInFrame;
        _compiledSceneGpuTransformsCameraView = _gpuTransformsCameraView;
        _compiledSceneCacheStateReason = "Compiled scene available";

        _compiledExternalLayers.Clear();
        int externalLayerCount = externalLayers?.Count ?? 0;
        for (int i = 0; i < externalLayerCount; i++)
        {
            var layer = externalLayers![i];
            _compiledExternalLayers.Add(new CompiledVisualVersion(layer, layer.ChangeVersion));
        }

        _compiledEmbeddedVisuals.Clear();
        for (int i = 0; i < _embeddedVisualsInFrame.Count; i++)
        {
            _compiledEmbeddedVisuals.Add(_embeddedVisualsInFrame[i]);
        }

        _compiledLayerOwners.Clear();
        foreach (var owner in _activeLayerTextureOwners)
        {
            if (owner.LayerTexture is { IsDisposed: false } texture)
            {
                _compiledLayerOwners.Add(new CompiledLayerVersion(owner, texture));
            }
        }

        _compiledEffectOwners.Clear();
        foreach (var entry in _effectTextures)
        {
            Visual owner = entry.Key;
            if (owner.Effect is { } effect &&
                _effectCacheKeys.TryGetValue(owner, out int cacheKey))
            {
                _compiledEffectOwners.Add(
                    new CompiledEffectVersion(
                        owner,
                        effect,
                        cacheKey,
                        entry.Value));
            }
        }
    }

    private void MarkCompiledSceneResourcesUsed()
    {
        _pathAtlas.MarkRetainedPathReplay();
        for (int i = 0; i < _compiledLayerOwners.Count; i++)
        {
            _activeLayerTextureOwners.Add(_compiledLayerOwners[i].Visual);
        }
    }

    private bool IsTextureBindable(GpuTexture? texture)
    {
        var textureContext = texture?.Context;
        return texture != null
            && !texture.IsDisposed
            && textureContext != null
            && !textureContext.IsDisposed
            && textureContext.SharesDeviceWith(_context)
            && texture.TexturePtr != null
            && texture.ViewPtr != null;
    }

    private CachedBindGroup GetOrCreatePersistentTextureBindGroup(
        GpuTexture texture,
        bool isOffscreen,
        TextureSamplingMode samplingMode,
        byte maxAnisotropy,
        TextureAddressMode addressModeU,
        TextureAddressMode addressModeV,
        BindGroupLayout* layout)
    {
        var cacheKey = new TextureCacheKey(
            texture.Id,
            texture.ViewGeneration,
            isOffscreen,
            samplingMode,
            maxAnisotropy,
            addressModeU,
            addressModeV);
        lock (_persistentTextureBindGroups)
        {
            if (_persistentTextureBindGroups.TryGetValue(
                    cacheKey,
                    out var cached))
            {
                cached.LastUsedFrame = _frameNumber;
                return cached;
            }
        }

        var entries = stackalloc BindGroupEntry[2];
        entries[0] = new BindGroupEntry
        {
            Binding = 0,
            Sampler = GetTextureSampler(
                samplingMode,
                maxAnisotropy,
                addressModeU,
                addressModeV)
        };
        entries[1] = new BindGroupEntry
        {
            Binding = 1,
            TextureView = texture.ViewPtr
        };
        var descriptor = new BindGroupDescriptor
        {
            Layout = layout,
            EntryCount = 2,
            Entries = entries
        };
        var created = new CachedBindGroup(
            (nint)_context.Api.DeviceCreateBindGroup(
                _context.Device,
                &descriptor),
            _frameNumber);

        nint redundantBindGroup = 0;
        CachedBindGroup result;
        lock (_persistentTextureBindGroups)
        {
            if (_persistentTextureBindGroups.TryGetValue(
                    cacheKey,
                    out var raced))
            {
                raced.LastUsedFrame = _frameNumber;
                redundantBindGroup = created.BindGroupPtr;
                result = raced;
            }
            else
            {
                _persistentTextureBindGroups[cacheKey] = created;
                result = created;
            }
        }

        if (redundantBindGroup != 0)
        {
            QueueBindGroupRelease(redundantBindGroup);
        }

        return result;
    }

    private void HandleTextureDisposed(WgpuDeviceIdentity deviceIdentity, ulong textureId)
    {
        if (Environment.HasShutdownStarted) return;
        // Texture retirement is process-wide, but cached bindings and scenes
        // belong to one device domain. Shared surfaces still receive retirement
        // from their owner; an unrelated device must not mutate this compositor.
        if (!ReferenceEquals(deviceIdentity, _deviceIdentity)) return;

        InvalidateCompiledScene("Texture disposed");

        RemoveMaskTexturePoolEntries(textureId);

        lock (_persistentTextureBindGroups)
        {
            TextureCacheKey[]? keysToRemove = null;
            int keysToRemoveCount = 0;
            try
            {
                var bindGroupEnumerator = _persistentTextureBindGroups.GetEnumerator();
                while (bindGroupEnumerator.MoveNext())
                {
                    var key = bindGroupEnumerator.Current.Key;
                    if (key.TextureId == textureId)
                    {
                        AddRemovalItem(ref keysToRemove, ref keysToRemoveCount, _persistentTextureBindGroups.Count, key);
                    }
                }

                for (int i = 0; i < keysToRemoveCount; i++)
                {
                    var key = keysToRemove![i];
                    if (_persistentTextureBindGroups.TryGetValue(key, out var cachedBg))
                    {
                        QueueBindGroupRelease(cachedBg.BindGroupPtr);
                        _persistentTextureBindGroups.Remove(key);
                    }
                }
            }
            finally
            {
                ReturnRemovalBuffer(keysToRemove, keysToRemoveCount);
            }
        }

        RemoveMaskBindGroups(_maskBindGroups, textureId);
        RemoveMaskRenderResources(textureId);
    }

    private void HandleStaticDxfBufferDisposed(DxfStaticBuffer buffer)
    {
        if (ReferenceEquals(buffer.Context, _context))
        {
            _compiledSceneReusable = false;
            _compiledSceneCacheStateReason = "Static DXF buffer disposed";
        }
    }

    private void RemoveMaskTexturePoolEntries(ulong textureId)
    {
        for (int i = _maskTexturePool.Count - 1; i >= 0; i--)
        {
            if (_maskTexturePool[i].Id == textureId)
            {
                _maskTexturePool.RemoveAt(i);
            }
        }

        GpuTexture? boundsKey = null;
        foreach (var texture in _maskTextureBounds.Keys)
        {
            if (texture.Id == textureId)
            {
                boundsKey = texture;
                break;
            }
        }

        if (boundsKey != null)
        {
            _maskTextureBounds.Remove(boundsKey);
        }
    }

    private void DisposeMaskTexturePool()
    {
        var pooledMaskTextures = RentListSnapshot(_maskTexturePool, out var pooledMaskTextureCount);
        _maskTexturePool.Clear();

        try
        {
            for (int i = 0; i < pooledMaskTextureCount; i++)
            {
                pooledMaskTextures[i].Dispose();
            }
        }
        finally
        {
            ReturnListSnapshot(pooledMaskTextures, pooledMaskTextureCount);
        }
    }

    private ulong GetMaskTexturePoolBytes()
    {
        ulong bytes = 0;
        for (int i = 0; i < _maskTexturePool.Count; i++)
        {
            var texture = _maskTexturePool[i];
            if (CanReuseMaskTexture(texture))
            {
                bytes += (ulong)texture.Width * texture.Height;
            }
        }

        return bytes;
    }

    private ulong GetMaskRenderScratchTextureBytes()
    {
        // Mask passes render directly into their bounded R8 textures.
        return 0UL;
    }

    private ulong GetEffectTextureBytes()
    {
        ulong bytes = 0;
        var enumerator = _effectTextures.Values.GetEnumerator();
        while (enumerator.MoveNext())
        {
            var textures = enumerator.Current;
            bytes += GetTextureBytes(textures.Source);
            bytes += GetTextureBytes(textures.Temporary);
            bytes += GetTextureBytes(textures.Destination);
        }

        return bytes;
    }

    private ulong GetLayerTextureBytes()
    {
        ulong bytes = 0;
        var enumerator = _allocatedLayerTextures.Values.GetEnumerator();
        while (enumerator.MoveNext())
        {
            bytes += GetTextureBytes(enumerator.Current);
        }

        bytes += GetAutoLayerCacheBytes();
        return bytes;
    }

    private ulong GetAdvancedBlendTextureBytes()
    {
        return GetTextureBytes(_advancedBlendScratchTexture) +
            GetTextureBytes(_advancedBlendSourceTexture);
    }

    private ulong GetMsaaTextureBytes()
    {
        return _msaaTexture == null
            ? 0UL
            : (ulong)_msaaWidth * _msaaHeight *
                GetTextureFormatBytesPerPixel(RenderFormat) *
                Math.Max(1u, Options.PrimarySampleCount);
    }

    private ulong GetTrackedIntermediateTextureBytes()
    {
        return GetMaskTexturePoolBytes() +
            GetMaskRenderScratchTextureBytes() +
            GetEffectTextureBytes() +
            GetLayerTextureBytes() +
            GetAdvancedBlendTextureBytes() +
            GetTextureBytes(_rasterPresentationTexture) +
            GetRetainedPresentationTextureBytes() +
            GetTextureBytes(_wavefrontColorTexture) +
            GetMsaaTextureBytes();
    }

    private static ulong GetTextureBytes(GpuTexture? texture)
    {
        if (texture == null || texture.IsDisposed)
        {
            return 0UL;
        }

        return (ulong)texture.Width *
            texture.Height *
            Math.Max(1u, texture.DepthOrArrayLayers) *
            Math.Max(1u, texture.SampleCount) *
            GetTextureFormatBytesPerPixel(texture.Format);
    }

    private static uint GetTextureFormatBytesPerPixel(TextureFormat format)
    {
        return format switch
        {
            TextureFormat.R8Unorm => 1u,
            TextureFormat.R16float => 2u,
            TextureFormat.Rgba16float => 8u,
            TextureFormat.Rgba32float => 16u,
            _ => 4u
        };
    }

    private void RemoveMaskBindGroups(
        Dictionary<GpuTexture, MaskBindGroupResource> cache,
        ulong textureId)
    {
        lock (cache)
        {
            GpuTexture[]? keysToRemove = null;
            int keysToRemoveCount = 0;
            try
            {
                var maskBindGroupEnumerator = cache.GetEnumerator();
                while (maskBindGroupEnumerator.MoveNext())
                {
                    var key = maskBindGroupEnumerator.Current.Key;
                    if (key.Id == textureId)
                    {
                        AddRemovalItem(ref keysToRemove, ref keysToRemoveCount, cache.Count, key);
                    }
                }

                for (int i = 0; i < keysToRemoveCount; i++)
                {
                    var key = keysToRemove![i];
                    if (cache.TryGetValue(key, out var resource))
                    {
                        QueueBindGroupRelease(resource.BindGroupPtr);
                        resource.SamplingBuffer.Dispose();
                        cache.Remove(key);
                    }
                }
            }
            finally
            {
                ReturnRemovalBuffer(keysToRemove, keysToRemoveCount);
            }
        }
    }

    private void RemoveMaskRenderResources(ulong textureId)
    {
        GpuTexture? keyToRemove = null;
        foreach (var key in _maskRenderResources.Keys)
        {
            if (key.Id == textureId)
            {
                keyToRemove = key;
                break;
            }
        }

        if (keyToRemove != null &&
            _maskRenderResources.Remove(keyToRemove, out var resource))
        {
            DisposeMaskRenderResource(resource);
        }
    }

    private void DisposeMaskRenderResource(MaskRenderResource resource)
    {
        if (!_context.IsDisposed)
        {
            QueueBindGroupRelease(resource.VectorUniformBindGroupPtr);
            QueueBindGroupRelease(resource.TextUniformBindGroupPtr);
            QueueBindGroupRelease(resource.TextureUniformBindGroupPtr);
            QueueBindGroupRelease(resource.HintedGlyphPaintUniformBindGroupPtr);
        }
        resource.UniformBuffer.Dispose();
    }

    private void QueueBindGroupRelease(nint bindGroupPtr)
    {
        if (bindGroupPtr != 0 && !_context.IsDisposed)
        {
            _context.QueueBindGroupDisposal((IntPtr)bindGroupPtr);
        }
    }

    private bool IsAttachedToAnyActiveRoot(Visual fe, Visual mainRoot, IReadOnlyList<Visual>? externalLayers, Visual? activeToolTip)
    {
        var node = fe;
        while (node != null)
        {
            if (node == mainRoot) return true;
            if (node == activeToolTip) return true;
            for (int i = 0; i < _embeddedVisualsInFrame.Count; i++)
            {
                if (node == _embeddedVisualsInFrame[i].Visual)
                    return true;
            }
            if (externalLayers != null)
            {
                for (int i = 0; i < externalLayers.Count; i++)
                {
                    if (node == externalLayers[i]) return true;
                }
            }
            node = node.Parent;
        }
        return false;
    }

    private void SweepUnusedEffectTextures(Visual mainRoot, IReadOnlyList<Visual>? externalLayers, Visual? activeToolTip)
    {
        if (_effectTextures.Count > 0)
        {
            Visual[]? detached = null;
            int detachedCount = 0;
            try
            {
                var effectTextureEnumerator = _effectTextures.GetEnumerator();
                while (effectTextureEnumerator.MoveNext())
                {
                    var fe = effectTextureEnumerator.Current.Key;
                    // Owned target generations retire through their independent
                    // cache/draw leases, never this borrowed-visual sweep.
                    if (fe is PreparedOwnedShaderVisual) continue;
                    if (!IsAttachedToAnyActiveRoot(fe, mainRoot, externalLayers, activeToolTip))
                    {
                        AddRemovalItem(ref detached, ref detachedCount, _effectTextures.Count, fe);
                    }
                }

                for (int i = 0; i < detachedCount; i++)
                {
                    var fe = detached![i];
                    if (_effectTextures.Remove(fe, out var textures))
                    {
                        textures.Dispose();
                    }
                    _effectCacheKeys.Remove(fe);
                    _wpfShaderEffectDrawParams.Remove(fe);
                }
            }
            finally
            {
                ReturnRemovalBuffer(detached, detachedCount);
            }
        }
    }

    private void SweepUnusedLayerTextures(Visual mainRoot, IReadOnlyList<Visual>? externalLayers, Visual? activeToolTip)
    {
        if (_allocatedLayerTextures.Count == 0)
        {
            return;
        }

        Visual[]? stale = null;
        int staleCount = 0;
        try
        {
            var layerTextureEnumerator = _allocatedLayerTextures.GetEnumerator();
            while (layerTextureEnumerator.MoveNext())
            {
                var entry = layerTextureEnumerator.Current;
                var owner = entry.Key;
                var texture = entry.Value;
                if (texture.IsDisposed
                    || !ReferenceEquals(owner.LayerTexture, texture)
                    || !_activeLayerTextureOwners.Contains(owner)
                    || !owner.IsVisible
                    || !UsesLayerCache(owner)
                    || !IsAttachedToAnyActiveRoot(owner, mainRoot, externalLayers, activeToolTip))
                {
                    AddRemovalItem(ref stale, ref staleCount, _allocatedLayerTextures.Count, owner);
                }
            }

            for (int i = 0; i < staleCount; i++)
            {
                var owner = stale![i];
                if (_allocatedLayerTextures.TryGetValue(owner, out var texture))
                {
                    ReleaseLayerTexture(owner, texture);
                }
            }
        }
        finally
        {
            ReturnRemovalBuffer(stale, staleCount);
        }
    }

    private void ReleaseLayerTexture(Visual owner, GpuTexture texture)
    {
        if (_allocatedLayerTextures.TryGetValue(owner, out var allocated)
            && ReferenceEquals(allocated, texture))
        {
            _allocatedLayerTextures.Remove(owner);
        }

        if (ReferenceEquals(owner.LayerTexture, texture))
        {
            owner.LayerTexture = null;
        }

        texture.Dispose();
    }

    private void PushClipRect(Rect localClip, Matrix4x4 transform)
    {
        CommitPendingDrawCalls();
        if (!IsAxisAlignedClipTransform(transform))
        {
            PathGeometry geometry =
                PrimitivePathGeometry.CreateRectangle(
                    localClip.X,
                    localClip.Y,
                    localClip.Width,
                    localClip.Height);
            RecordGeometryMaskKind(geometry, transform);
            if (!TryPushAnalyticCanonicalGeometryMask(
                    geometry,
                    transform))
            {
                PushGeometryMask(geometry, transform);
            }
            _clipScopeIsGeometryMask.Push(true);
            return;
        }

        var p0 = Vector2.Transform(new Vector2(localClip.X, localClip.Y), transform);
        var p1 = Vector2.Transform(new Vector2(localClip.X + localClip.Width, localClip.Y), transform);
        var p2 = Vector2.Transform(new Vector2(localClip.X + localClip.Width, localClip.Y + localClip.Height), transform);
        var p3 = Vector2.Transform(new Vector2(localClip.X, localClip.Y + localClip.Height), transform);

        float x1 = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
        float y1 = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
        float x2 = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
        float y2 = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));

        var screenClip = new Rect(x1, y1, x2 - x1, y2 - y1);

        if (_activeClipRect.HasValue)
        {
            float cx1 = Math.Max(_activeClipRect.Value.X, screenClip.X);
            float cy1 = Math.Max(_activeClipRect.Value.Y, screenClip.Y);
            float cx2 = Math.Min(_activeClipRect.Value.X + _activeClipRect.Value.Width, screenClip.X + screenClip.Width);
            float cy2 = Math.Min(_activeClipRect.Value.Y + _activeClipRect.Value.Height, screenClip.Y + screenClip.Height);
            _activeClipRect = new Rect(cx1, cy1, Math.Max(0f, cx2 - cx1), Math.Max(0f, cy2 - cy1));
        }
        else
        {
            _activeClipRect = screenClip;
        }
        _clipStack.Push(_activeClipRect.Value);
        _clipScopeIsGeometryMask.Push(false);
    }

    private void PopClipRect()
    {
        CommitPendingDrawCalls();
        if (_clipScopeIsGeometryMask.Count > 0 && _clipScopeIsGeometryMask.Pop())
        {
            PopGeometryMask();
            return;
        }

        if (_clipStack.Count > 0)
        {
            _clipStack.Pop();
            _activeClipRect = _clipStack.Count > 0 ? _clipStack.Peek() : null;
        }
    }

    private static bool IsAxisAlignedClipTransform(Matrix4x4 transform)
    {
        const float epsilon = 0.0001f;
        return MathF.Abs(transform.M12) <= epsilon && MathF.Abs(transform.M21) <= epsilon;
    }

    private void RestoreClipScopeStack(bool[] savedClipScopeIsGeometryMask, int count)
    {
        RestoreStack(ref _clipScopeIsGeometryMask, savedClipScopeIsGeometryMask, count);
    }

    private static T[] RentListSnapshot<T>(List<T> list, out int count)
    {
        count = list.Count;
        if (count == 0)
        {
            return Array.Empty<T>();
        }

        var snapshot = ArrayPool<T>.Shared.Rent(count);
        CollectionsMarshal.AsSpan(list).CopyTo(snapshot);
        return snapshot;
    }

    private static T[] RentStackSnapshot<T>(in SmallValueStack<T> stack, out int count)
    {
        count = stack.Count;
        if (count == 0)
        {
            return Array.Empty<T>();
        }

        var snapshot = ArrayPool<T>.Shared.Rent(count);
        stack.CopyToStackOrder(snapshot);
        return snapshot;
    }

    private static void RestoreStack<T>(ref SmallValueStack<T> stack, T[] snapshot, int count)
    {
        stack.Clear();
        for (int i = count - 1; i >= 0; i--)
        {
            stack.Push(snapshot[i]);
        }
    }

    private static void RestoreList<T>(List<T> list, T[] snapshot, int count)
    {
        list.Clear();
        if (count == 0)
        {
            return;
        }

        list.EnsureCapacity(count);
        CollectionsMarshal.SetCount(list, count);
        snapshot.AsSpan(0, count).CopyTo(CollectionsMarshal.AsSpan(list));
    }

    private static void ReturnStackSnapshot<T>(T[] snapshot, int count)
    {
        ReturnSnapshot(snapshot, count);
    }

    private static void ReturnListSnapshot<T>(T[] snapshot, int count)
    {
        ReturnSnapshot(snapshot, count);
    }

    private struct SmallValueStack<T> : IDisposable
    {
        private const int InitialArrayCapacity = 4;

        private T _first;
        private T[]? _items;
        private int _count;

        public readonly int Count => _count;

        public void EnsureCapacity(int capacity)
        {
            if (capacity > 1) EnsureArray(capacity);
        }

        public void Push(T item)
        {
            if (_count == 0)
            {
                _first = item;
                if (_items != null)
                {
                    _items[0] = item;
                }

                _count = 1;
                return;
            }

            var items = EnsureArray(_count + 1);
            items[_count] = item;
            _count++;
        }

        public T Pop()
        {
            if (_count == 0)
            {
                throw new InvalidOperationException("Cannot pop an empty stack.");
            }

            _count--;
            if (_items != null)
            {
                var item = _items[_count];
                ClearSlot(_count);
                return item;
            }

            var first = _first;
            ClearFirst();
            return first;
        }

        public readonly T Peek()
        {
            if (_count == 0)
            {
                throw new InvalidOperationException("Cannot peek an empty stack.");
            }

            return _items != null
                ? _items[_count - 1]
                : _first;
        }

        public readonly void CopyToStackOrder(T[] destination)
        {
            if (_count == 0)
            {
                return;
            }

            if (_items != null)
            {
                for (int i = 0, source = _count - 1; source >= 0; i++, source--)
                {
                    destination[i] = _items[source];
                }

                return;
            }

            destination[0] = _first;
        }

        public void Clear()
        {
            if (_items != null)
            {
                if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                {
                    Array.Clear(_items, 0, _count);
                    _first = default!;
                }
            }
            else
            {
                ClearFirst();
            }

            _count = 0;
        }

        public void Dispose()
        {
            var items = _items;
            _items = null;
            _count = 0;
            _first = default!;

            if (items != null)
            {
                ArrayPool<T>.Shared.Return(items, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
            }
        }

        private T[] EnsureArray(int capacity)
        {
            var items = _items;
            if (items == null)
            {
                items = ArrayPool<T>.Shared.Rent(Math.Max(InitialArrayCapacity, capacity));
                items[0] = _first;
                _items = items;
                return items;
            }

            if (capacity <= items.Length)
            {
                return items;
            }

            var larger = ArrayPool<T>.Shared.Rent(Math.Max(capacity, items.Length * 2));
            Array.Copy(items, larger, _count);
            ArrayPool<T>.Shared.Return(items, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
            _items = larger;
            return larger;
        }

        private void ClearSlot(int index)
        {
            if (!RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                return;
            }

            _items![index] = default!;
            if (_count == 0)
            {
                _first = default!;
            }
        }

        private void ClearFirst()
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                _first = default!;
            }
        }
    }

    private static void AddRemovalItem<T>(ref T[]? buffer, ref int count, int capacity, T item)
    {
        buffer ??= ArrayPool<T>.Shared.Rent(Math.Max(1, capacity));
        if (count >= buffer.Length)
        {
            var larger = ArrayPool<T>.Shared.Rent(buffer.Length * 2);
            buffer.AsSpan(0, count).CopyTo(larger);
            ReturnSnapshot(buffer, count);
            buffer = larger;
        }

        buffer[count++] = item;
    }

    private static void ReturnRemovalBuffer<T>(T[]? buffer, int count)
    {
        if (buffer == null)
        {
            return;
        }

        if (count == 0)
        {
            ArrayPool<T>.Shared.Return(buffer);
        }
        else
        {
            ReturnSnapshot(buffer, count);
        }
    }

    private static void ReturnSnapshot<T>(T[] snapshot, int count)
    {
        if (count == 0)
        {
            return;
        }

        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            Array.Clear(snapshot, 0, count);
        }
        ArrayPool<T>.Shared.Return(snapshot);
    }

    private List<CompositorDrawCall> RentDrawCallList(int capacity)
    {
        if (_drawCallListPool.Count > 0)
        {
            var list = _drawCallListPool.Pop();
            if (capacity > list.Capacity)
            {
                list.Capacity = capacity;
            }

            return list;
        }

        return new List<CompositorDrawCall>(capacity);
    }

    private void ReturnDrawCallList(List<CompositorDrawCall> list)
    {
        list.Clear();
        if (list.Capacity > MaxPooledDrawCallListCapacity ||
            _drawCallListPool.Count >= MaxPooledDrawCallLists)
        {
            return;
        }

        _drawCallListPool.Push(list);
    }

    private List<CompositorDrawCall> RentMaskDrawCallList(int capacity)
    {
        return RentDrawCallList(capacity);
    }

    private void ReturnMaskDrawCallList(List<CompositorDrawCall> list)
    {
        ReturnDrawCallList(list);
    }

    private void ReturnMaskRenderPassDrawCallLists()
    {
        var maskPassCount = _maskRenderPasses.Count;
        for (var maskPassIndex = 0; maskPassIndex < maskPassCount; maskPassIndex++)
        {
            var maskPass = _maskRenderPasses[maskPassIndex];
            ReturnMaskDrawCallList(maskPass.DrawCalls);
        }

        _maskRenderPasses.Clear();
    }

    private void ReturnPendingMaskTexturesToPool()
    {
        var maskTextureCount = _masksToReturnToPool.Count;
        for (var maskTextureIndex = 0; maskTextureIndex < maskTextureCount; maskTextureIndex++)
        {
            _maskTexturePool.Add(_masksToReturnToPool[maskTextureIndex]);
        }

        _masksToReturnToPool.Clear();
        TrimMaskTexturePool(maskTextureCount);
        ReturnAnalyticMaskResourcesToPool();
        ReturnMaskRenderPassDrawCallLists();
    }

    private void TrimMaskTexturePool(int currentDemand)
    {
        _peakMaskTextureDemand = Math.Max(_peakMaskTextureDemand, currentDemand);
        _recentMaskTextureDemand[_recentMaskTextureDemandIndex] = currentDemand;
        _recentMaskTextureDemandIndex =
            (_recentMaskTextureDemandIndex + 1) % _recentMaskTextureDemand.Length;
        _recentMaskTextureDemandCount = Math.Min(
            _recentMaskTextureDemandCount + 1,
            _recentMaskTextureDemand.Length);

        int recentPeak = 0;
        for (int i = 0; i < _recentMaskTextureDemandCount; i++)
        {
            recentPeak = Math.Max(recentPeak, _recentMaskTextureDemand[i]);
        }

        int slack = Math.Max(2, (recentPeak + 3) / 4);
        _maskTextureRetentionLimit = Math.Min(
            Options.MaximumPooledMaskTextures,
            Math.Max(2, recentPeak + slack));

        int excess = _maskTexturePool.Count - _maskTextureRetentionLimit;
        for (int i = 0; i < excess; i++)
        {
            var texture = _maskTexturePool[0];
            _maskTexturePool.RemoveAt(0);
            texture.Dispose();
        }
    }

    private void PushOpacityValue(float opacity)
    {
        _opacityStack.Push(_activeOpacity);
        _activeOpacity *= opacity;
    }

    private void PopOpacityValue()
    {
        if (_opacityStack.Count > 0)
        {
            _activeOpacity = _opacityStack.Pop();
        }
        else
        {
            _activeOpacity = 1.0f;
        }
    }

    [ThreadStatic]
    private static List<DrawingContext>? _contextPool;

    [ThreadStatic]
    private static int _poolIndex;

    private static DrawingContext GetDrawingContext()
    {
        _contextPool ??= new List<DrawingContext>();
        if (_poolIndex >= _contextPool.Count)
        {
            _contextPool.Add(new DrawingContext());
        }
        var ctx = _contextPool[_poolIndex++];
        ctx.Clear();
        return ctx;
    }

    private static void ReleaseDrawingContext()
    {
        _poolIndex--;
    }

    private sealed class RetainedVisualCommands
    {
        public DrawingContext Context { get; } = new();

        public long RenderContentVersion { get; set; }

        public uint TargetWidth { get; set; }

        public uint TargetHeight { get; set; }

        public float DpiScale { get; set; }
    }

    private static bool CanRetainVisualCommands(DrawingContext context)
    {
        if (context.Commands.Count == 0 ||
            context.RetainedResourceCount != 0 ||
            context.PointBuffer.Count != 0 ||
            context.DoubleBuffer.Count != 0 ||
            context.Line3DBuffer.Count != 0 ||
            context.FloatBuffer.Count != 0)
        {
            return false;
        }

        var commands = context.Commands;
        for (int commandIndex = 0; commandIndex < commands.Count; commandIndex++)
        {
            if (commands[commandIndex].Type is not (
                RenderCommandType.DrawRect or
                RenderCommandType.DrawPath or
                RenderCommandType.DrawText or
                RenderCommandType.PushClip or
                RenderCommandType.PopClip or
                RenderCommandType.PushOpacity or
                RenderCommandType.PopOpacity or
                RenderCommandType.DrawLine or
                RenderCommandType.DrawEllipse or
                RenderCommandType.DrawDotGrid or
                RenderCommandType.DrawDeviceDotGrid or
                RenderCommandType.DrawCircle or
                RenderCommandType.DrawRoundedRect or
                RenderCommandType.DrawBezier or
                RenderCommandType.DrawCubicBezier or
                RenderCommandType.FillTriangle or
                RenderCommandType.FillQuad or
                RenderCommandType.PushGeometryClip or
                RenderCommandType.PopGeometryClip or
                RenderCommandType.PushBlendMode or
                RenderCommandType.PopBlendMode or
                RenderCommandType.DrawGlyphRun))
            {
                return false;
            }
        }

        return true;
    }

    private void CompileVisualTree(Visual node, Matrix4x4 parentTransform)
    {
        CompileVisualTree(node, parentTransform, offsetOverride: null);
    }

    private void CompileVisualTree(
        Visual node,
        Matrix4x4 parentTransform,
        Vector2? offsetOverride,
        bool includeLocalTransform = true,
        bool includeLocalVisualState = true,
        bool includeLocalOpacityOnly = false)
    {
        // Ownership checks reject retained-tree cycles when children are
        // attached. Keep a separate corruption guard here, but allow the
        // deeply nested trees produced by real control templates.
        const int maximumVisualCompilationDepth = 256;
        int depth = checked(++_visualCompilationDepth);
        try
        {
            if (depth > maximumVisualCompilationDepth)
            {
                throw new InvalidOperationException(
                    "The retained visual tree exceeded the bounded compilation " +
                    $"depth ({maximumVisualCompilationDepth}). " +
                    $"Visual={node.GetType().FullName}, " +
                    $"parent={node.Parent?.GetType().FullName ?? "<none>"}, " +
                    $"children={(node is ContainerVisual container ? container.Children.Count : 0)}.");
            }

            CompileVisualTreeCore(
                node,
                parentTransform,
                offsetOverride,
                includeLocalTransform,
                includeLocalVisualState,
                includeLocalOpacityOnly);
        }
        finally
        {
            _visualCompilationDepth--;
        }
    }

    private void CompileVisualTreeCore(
        Visual node,
        Matrix4x4 parentTransform,
        Vector2? offsetOverride,
        bool includeLocalTransform,
        bool includeLocalVisualState,
        bool includeLocalOpacityOnly)
    {
        // DrawingContext command storage can change without invalidating its owning
        // visual, so populated drawing visuals cannot participate in compiled-scene
        // reuse. An empty drawing visual contributes no command data and is safe to
        // cache; this is common for hosts that keep an optional overlay visual.
        if (node is DrawingVisual drawingVisual
            && drawingVisual.Context.Commands.Count != 0)
        {
            _compiledSceneContainsDrawingVisual = true;
        }

        if (!node.IsVisible)
        {
            node.IsDirty = false;
            return;
        }

        bool sourceShaderOutput = node.Effect is WpfShaderEffect { CaptureSourceVisualOpacity: true } &&
            !_elementsRenderingEffects.Contains(node);
        if (((includeLocalVisualState || includeLocalOpacityOnly) && node.Opacity <= 0.0001f && !sourceShaderOutput)
            || _activeOpacity <= 0.0001f)
        {
            if (Options.EnableGpuHitTesting && !_suspendHitTestCacheWrites &&
                node is ISourceGeometryHitTestCommands)
                _hitTestCacheBuilder.AddSourceVisual(node, parentTransform,
                    offsetOverride, includeLocalTransform, includeLocalVisualState,
                    _sourceHitTestEmbeddedVisualObserver);
            node.IsDirty = false;
            return;
        }

        if (node.Effect != null && !_elementsRenderingEffects.Contains(node))
        {
            ApplyAndDrawEffect(node, parentTransform);
            return;
        }

        if (UsesLayerCache(node) && !_elementsRenderingLayers.Contains(node))
        {
            // A source shader captures cached content in its input frame too.
            // The cache retains its own storage/raster policy; only its final
            // placement and root opacity scope belong to this private capture.
            Matrix4x4? inputTransform = includeLocalOpacityOnly
                ? Matrix4x4.CreateTranslation(offsetOverride.GetValueOrDefault().X,
                    offsetOverride.GetValueOrDefault().Y, 0f) * parentTransform
                : null;
            ApplyAndDrawLayer(node, parentTransform, inputTransform, includeLocalOpacityOnly);
            return;
        }

        if (TryReplayAutoLayerCache(
            node,
            parentTransform,
            offsetOverride,
            includeLocalTransform,
            includeLocalVisualState,
            includeLocalOpacityOnly))
        {
            return;
        }

        // 1. Calculate global transform
        var localTransform = includeLocalTransform
            ? offsetOverride.HasValue
                ? node.GetLocalTransform(offsetOverride.Value)
                : node.GetLocalTransform()
            : Matrix4x4.CreateTranslation(offsetOverride.GetValueOrDefault().X, offsetOverride.GetValueOrDefault().Y, 0f);
        var globalTransform = localTransform * parentTransform;

        // O(1) conservative subtree bounds culling when hit-test capture is not
        // active for this pass. Any visual subtree whose conservative local AABB
        // lies strictly outside the active clip or render/damage cull rect can be
        // skipped before pushing clip/opacity scopes or visiting children.
        if (includeLocalVisualState &&
            includeLocalTransform &&
            !offsetOverride.HasValue &&
            ActiveCompilationContext == null &&
            !_useGpuTransformsActive &&
            (!ShouldCollectHitTestDuringRender || _suspendHitTestCacheWrites) &&
            (_hasRenderCullRect || _activeClipRect.HasValue) &&
            IsFiniteAffine2D(globalTransform) &&
            node.TryGetConservativeSubtreeLocalBounds(out Rect subtreeLocalBounds))
        {
            if (subtreeLocalBounds.Width <= 0f || subtreeLocalBounds.Height <= 0f)
            {
                node.IsDirty = false;
                return;
            }

            Rect screenBounds;
            if (globalTransform.M11 == 1f && globalTransform.M22 == 1f &&
                globalTransform.M12 == 0f && globalTransform.M21 == 0f)
            {
                screenBounds = new Rect(
                    subtreeLocalBounds.X + globalTransform.M41,
                    subtreeLocalBounds.Y + globalTransform.M42,
                    subtreeLocalBounds.Width,
                    subtreeLocalBounds.Height);
            }
            else
            {
                Vector2 p0 = Vector2.Transform(new Vector2(subtreeLocalBounds.X, subtreeLocalBounds.Y), globalTransform);
                Vector2 p1 = Vector2.Transform(new Vector2(subtreeLocalBounds.X + subtreeLocalBounds.Width, subtreeLocalBounds.Y), globalTransform);
                Vector2 p2 = Vector2.Transform(new Vector2(subtreeLocalBounds.X, subtreeLocalBounds.Y + subtreeLocalBounds.Height), globalTransform);
                Vector2 p3 = Vector2.Transform(new Vector2(subtreeLocalBounds.X + subtreeLocalBounds.Width, subtreeLocalBounds.Y + subtreeLocalBounds.Height), globalTransform);
                float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
                float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
                float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
                float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
                screenBounds = new Rect(minX, minY, maxX - minX, maxY - minY);
            }

            if ((_activeClipRect is { } activeClip && !RectsIntersect(screenBounds, activeClip)) ||
                (_hasRenderCullRect && !RectsIntersect(screenBounds, _renderCullRect)))
            {
                node.IsDirty = false;
                return;
            }
        }

        var visualScope = includeLocalVisualState
            ? PushVisualCompositeScope(node, globalTransform, parentTransform)
            : includeLocalOpacityOnly
                ? PushVisualOpacityScope(node, globalTransform)
                : VisualCompositeScope.None;

        // O(1) empty-clip & damage-cull subtree pruning. A zero-area clip can
        // never admit any descendant drawing or hit-testing; an active clip
        // disjoint from the render cull rect can skip the entire subtree when
        // hit testing is inactive (or skip drawing while preserving hit-test).
        if (ActiveCompilationContext == null &&
            !_useGpuTransformsActive &&
            _activeClipRect is { } currentActiveClip)
        {
            if (currentActiveClip.Width <= 0f || currentActiveClip.Height <= 0f)
            {
                PopVisualCompositeScope(node, visualScope);
                node.IsDirty = false;
                return;
            }

            if (_hasRenderCullRect && !RectsIntersect(currentActiveClip, _renderCullRect))
            {
                if (Options.EnableGpuHitTesting && !_suspendHitTestCacheWrites)
                {
                    AddVisualHitTestBounds(node, globalTransform);
                    AddDescendantVisualHitTestBounds(node, globalTransform);
                }
                PopVisualCompositeScope(node, visualScope);
                node.IsDirty = false;
                return;
            }
        }

        AutoLayerObserveScope autoLayerObserveScope =
            TryBeginAutoLayerObservation(node, globalTransform);

        AddVisualHitTestBounds(node, globalTransform);
        bool compileLocalCommands = !IsLocalRenderOutsideActiveClip(node, globalTransform);

        bool isTemplated = node.HasTemplate;
        if (isTemplated)
        {
            if (node is ContainerVisual container)
            {
                CompileContainerChildren(container, globalTransform);
            }
        }

        // 2. Playback recorded commands. Bounds-aware visuals can skip their direct
        // command stream when fully clipped, while descendants remain independently
        // traversed so overflow content is never dropped.
        var ownedRenderCommandCache = node as IOwnedRenderCommandCache;
        bool replayedIncrementalPage =
            compileLocalCommands &&
            ownedRenderCommandCache?.HasRenderCommands == true &&
            TryReplayIncrementalScenePage(node, globalTransform);
        if (compileLocalCommands &&
            !replayedIncrementalPage &&
            (ownedRenderCommandCache == null ||
             ownedRenderCommandCache.HasRenderCommands))
        {
            bool ownsRenderCommandCache = ownedRenderCommandCache != null;
            RetainedVisualCommands? retainedCommands = null;
            bool hasRetainedCommands = !ownsRenderCommandCache && node is not DrawingVisual &&
                _retainedVisualCommands.TryGetValue(node, out retainedCommands);
            bool reuseRetainedCommands = hasRetainedCommands &&
                retainedCommands!.RenderContentVersion == node.RenderContentVersion &&
                retainedCommands.TargetWidth == _currentWidth &&
                retainedCommands.TargetHeight == _currentHeight &&
                retainedCommands.DpiScale == _currentDpiScale;
            // The base DrawingVisual renderer only appends its retained Context.
            // Replay that storage directly so picture/resource leases are not
            // AddRef'd into a pooled context on every frame. Preserve virtual
            // OnRender dispatch for derived drawing-visual implementations.
            DrawingContext? drawingVisualContext =
                node.GetType() == typeof(DrawingVisual) &&
                node is DrawingVisual directDrawingVisual
                    ? directDrawingVisual.Context
                    : null;
            bool usesDrawingVisualContext =
                !hasRetainedCommands &&
                !ownsRenderCommandCache &&
                drawingVisualContext is not null;
            bool usesPooledContext =
                !hasRetainedCommands &&
                !ownsRenderCommandCache &&
                !usesDrawingVisualContext;
            bool keepRetainedCommands = reuseRetainedCommands;
            var ctx = ownedRenderCommandCache?.GetOrUpdateRenderCommandCache() ??
                (hasRetainedCommands
                    ? retainedCommands!.Context
                    : usesDrawingVisualContext
                        ? drawingVisualContext!
                        : GetDrawingContext());
            try
            {
                if (!reuseRetainedCommands)
                {
                    if (hasRetainedCommands)
                    {
                        ctx.Clear();
                    }

                    if (!ownsRenderCommandCache && !usesDrawingVisualContext)
                    {
                        node.OnRender(ctx);
                    }
                    if (!ownsRenderCommandCache &&
                        node is not DrawingVisual &&
                        CanRetainVisualCommands(ctx))
                    {
                        if (hasRetainedCommands)
                        {
                            retainedCommands!.RenderContentVersion = node.RenderContentVersion;
                            retainedCommands.TargetWidth = _currentWidth;
                            retainedCommands.TargetHeight = _currentHeight;
                            retainedCommands.DpiScale = _currentDpiScale;
                            keepRetainedCommands = true;
                        }
                        else
                        {
                            var cached = new RetainedVisualCommands
                            {
                                RenderContentVersion = node.RenderContentVersion,
                                TargetWidth = _currentWidth,
                                TargetHeight = _currentHeight,
                                DpiScale = _currentDpiScale
                            };
                            cached.Context.Append(ctx);
                            _retainedVisualCommands.Add(node, cached);
                        }
                    }
                }

                var commands = ctx.Commands;
                var commandCount = ownsRenderCommandCache
                    ? ownedRenderCommandCache!.RenderCommandCount
                    : commands.Count;
                bool captureIncrementalPage =
                    TryBeginIncrementalScenePage(
                        node,
                        commands,
                        ownedRenderCommandCache,
                        out IncrementalScenePageBoundary incrementalPageBoundary);
                for (var commandIndex = 0; commandIndex < commandCount; commandIndex++)
                {
                    RenderCommand command = ownsRenderCommandCache
                        ? ownedRenderCommandCache!.GetRenderCommand(commandIndex)
                        : commands[commandIndex];
                    CompileVisualCommand(
                        node,
                        ctx,
                        command,
                        globalTransform);
                }
                if (captureIncrementalPage)
                {
                    CompleteIncrementalScenePage(
                        node,
                        globalTransform,
                        incrementalPageBoundary);
                }
            }
            finally
            {
                if (usesPooledContext)
                {
                    ctx.MoveRetainedResourcesTo(
                        _frameRetainedResources);
                    ctx.Clear();
                    ReleaseDrawingContext();
                }
                else if (ownsRenderCommandCache)
                {
                    // The context belongs to the visual. Clearing it here discards
                    // the visual's immutable-until-invalidated command stream while
                    // leaving that cache marked clean, so nested text disappears on
                    // the next compilation after its first successful frame.
                    _retainedVisualCommands.Remove(node);
                }
                else if (!usesDrawingVisualContext && !keepRetainedCommands)
                {
                    _retainedVisualCommands.Remove(node);
                    ctx.Clear();
                }
            }
        }

        if (!isTemplated)
        {
            if (node is ContainerVisual container)
            {
                CompileContainerChildren(container, globalTransform);
            }
        }

        if (autoLayerObserveScope.Active)
        {
            CompleteAutoLayerObservation(node, autoLayerObserveScope);
        }

        PopVisualCompositeScope(node, visualScope);

        node.IsDirty = false;
    }

    private void CompileContainerChildren(ContainerVisual container, in Matrix4x4 globalTransform)
    {
        var children = container.Children;
        int count = children.Count;
        if (count >= ContainerVisual.SpatialHierarchyMinChildren &&
            ActiveCompilationContext == null &&
            !_useGpuTransformsActive &&
            (!ShouldCollectHitTestDuringRender || _suspendHitTestCacheWrites) &&
            (_hasRenderCullRect || _activeClipRect.HasValue) &&
            IsFiniteAffine2D(globalTransform) &&
            container.TryGetChildSpatialHierarchy(
                out Rect[] rangeBounds,
                out int rangeCount,
                out Rect[] blockBounds,
                out int blockCount))
        {
            Rect screenCull = _hasRenderCullRect && _activeClipRect.HasValue
                ? IntersectRect(_renderCullRect, _activeClipRect.Value)
                : _hasRenderCullRect
                    ? _renderCullRect
                    : _activeClipRect!.Value;
            if (screenCull.Width <= 0f || screenCull.Height <= 0f)
            {
                return;
            }
            if (TryComputeLocalCullRect(screenCull, globalTransform, out Rect localCull))
            {
                for (int b = 0; b < blockCount; b++)
                {
                    if (!RectsIntersect(blockBounds[b], localCull))
                    {
                        continue;
                    }
                    int rStart = b << ContainerVisual.SpatialBlockShift;
                    int rEnd = Math.Min(rangeCount, rStart + ContainerVisual.SpatialBlockSize);
                    for (int r = rStart; r < rEnd; r++)
                    {
                        if (!RectsIntersect(rangeBounds[r], localCull))
                        {
                            continue;
                        }
                        int cStart = r << ContainerVisual.SpatialRangeShift;
                        int cEnd = Math.Min(count, cStart + ContainerVisual.SpatialRangeSize);
                        for (int i = cStart; i < cEnd; i++)
                        {
                            CompileVisualTree(children[i], globalTransform);
                        }
                    }
                }
                return;
            }
        }

        for (int i = 0; i < count; i++)
        {
            CompileVisualTree(children[i], globalTransform);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CompileVisualCommand(
        Visual node,
        DrawingContext context,
        RenderCommand command,
        Matrix4x4 globalTransform)
    {
        if (command.HitTestId == 0 && node is ISourceGeometryHitTestCommands)
            command.HitTestId = node.HitTestId;
        int vectorStart = _vectorVerticesList.Count;
        int textStart = _textVerticesList.Count;
        Matrix4x4 activeTransform = command.UseGpuTransforms
            ? Matrix4x4.Identity
            : globalTransform;
        if (command.Type != RenderCommandType.DrawPath)
        {
            activeTransform = command.Transform == default
                ? activeTransform
                : command.Transform * activeTransform;
        }
        Matrix4x4 hitTestTransform = ResolveHitTestTransform(
            command,
            globalTransform,
            activeTransform);

        bool savedUseGpuTransformsActive = _useGpuTransformsActive;
        Matrix4x4 savedCameraViewMatrix = _cameraViewMatrix;
        try
        {
            if (command.UseGpuTransforms)
            {
                _useGpuTransformsActive = true;
                _cameraViewMatrix = command.CameraView * globalTransform;
                _hasGpuTransformsInFrame = true;
                _gpuTransformsCameraView = command.CameraView * globalTransform;
            }

            AddHitTestStateCommand(command, hitTestTransform);

            switch (command.Type)
            {
                case RenderCommandType.DrawRect:
                    CompileRectCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawPath:
                    CompilePathCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawHatch:
                    CompileHatchCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawAcisSolid:
                    CompileAcisCommand(context, command, activeTransform);
                    break;
                case RenderCommandType.DrawText:
                    CompileTextCommand(
                        command,
                        node as ITextLayoutProvider,
                        activeTransform);
                    break;
                case RenderCommandType.DrawTexture:
                    CompileTextureCommand(command, activeTransform);
                    break;
                case RenderCommandType.PushGeometryClip:
                    if (command.Path != null)
                        PushGeometryClipValue(command.Path, activeTransform);
                    break;
                case RenderCommandType.PopGeometryClip:
                    PopClipRect();
                    break;
                case RenderCommandType.PushOpacityMask:
                    if (command.Picture != null)
                    {
                        PushOpacityMaskValue(
                            command.Picture,
                            command.Rect,
                            activeTransform);
                    }
                    else if (command.Path != null && command.Pen != null)
                    {
                        PushOpacityMaskValue(
                            command.Path,
                            command.Pen,
                            command.Rect,
                            activeTransform,
                            command.IsPenThicknessLocal,
                            command.Transform,
                            command.GeometryCache,
                            command.IsEdgeAliased);
                    }
                    else if (command.Brush != null)
                    {
                        PushOpacityMaskValue(
                            command.Brush,
                            command.Rect,
                            activeTransform);
                    }
                    break;
                case RenderCommandType.PopOpacityMask:
                    PopOpacityMaskValue();
                    break;
                case RenderCommandType.PushBlendMode:
                    CommitPendingDrawCalls();
                    _blendModeStack.Push(_activeBlendMode);
                    _activeBlendMode = (GpuBlendMode)command.IntParam;
                    break;
                case RenderCommandType.PopBlendMode:
                    CommitPendingDrawCalls();
                    _activeBlendMode = _blendModeStack.Count > 0
                        ? _blendModeStack.Pop()
                        : GpuBlendMode.SrcOver;
                    break;
                case RenderCommandType.PushClip:
                    PushClipRect(command.Rect, activeTransform);
                    break;
                case RenderCommandType.PopClip:
                    PopClipRect();
                    break;
                case RenderCommandType.PushOpacity:
                    PushOpacityValue(command.FontSize);
                    break;
                case RenderCommandType.PopOpacity:
                    PopOpacityValue();
                    break;
                case RenderCommandType.DrawLine:
                    CompileLineCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawLine3D:
                    CompileLine3DCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawEllipse:
                    CompileEllipseCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawDotGrid:
                    CompileDotGridCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawDeviceDotGrid:
                    CompileDeviceDotGridCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawCircle:
                    CompileCircleCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawRoundedRect:
                    CompileRoundedRectCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawBezier:
                    CompileBezierCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawCubicBezier:
                    CompileCubicBezierCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawPolyline:
                    CompilePolylineCommand(context, command, activeTransform);
                    break;
                case RenderCommandType.DrawSpline:
                    CompileSplineCommand(context, command, activeTransform);
                    break;
                case RenderCommandType.FillTriangle:
                    CompileFillTriangleCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawVertexMesh:
                    CompileVertexMeshCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawPointBatch:
                    CompilePointBatchCommand(context, command, activeTransform);
                    break;
                case RenderCommandType.FillQuad:
                    CompileFillQuadCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawStaticDxf:
                    if (_suppressCachedClearType)
                        throw new NotSupportedException("A precompiled DXF buffer cannot override its baked text raster policy during cache capture.");
                    CommitPendingDrawCalls();
                    _drawCalls.Add(new CompositorDrawCall
                    {
                        Type = DrawCallType.StaticDxf,
                        StaticBuffer = command.StaticBuffer,
                        Transform = activeTransform,
                        ClipRect = _activeClipRect,
                        MaskTexture = _maskStack.Count > 0
                            ? _maskStack.Peek().Texture
                            : null,
                        MaskBindGroupOverride = GetActiveMaskBindGroupOverride(),
                        BlendMode = _activeBlendMode
                    });
                    _pendingVectorStart = (uint)_vectorIndicesList.Count;
                    _pendingTextStart = (uint)_textVerticesList.Count;
                    break;
                case RenderCommandType.DrawExtension:
                    CompileExtensionCommand(
                        context,
                        command,
                        activeTransform);
                    break;
                case RenderCommandType.DrawGpuLineSeries:
                    CompileGpuLineSeriesCommand(
                        context,
                        command,
                        activeTransform);
                    break;
                case RenderCommandType.DrawGpuScatterSeries:
                    CompileGpuScatterSeriesCommand(
                        context,
                        command,
                        activeTransform);
                    break;
                case RenderCommandType.DrawPicture:
                    CompilePicture(
                        command.Picture,
                        activeTransform,
                        hitTestTransform);
                    break;
                case RenderCommandType.DrawVisual:
                    CompileEmbeddedVisual(command.Visual, activeTransform);
                    break;
                case RenderCommandType.DrawGlyphRun:
                    CompileGlyphRunCommand(command, activeTransform);
                    break;
                case RenderCommandType.DrawHintedGlyphs:
                    CompileHintedGlyphCommand(command, activeTransform);
                    break;
            }

            AddHitTestDrawCommand(command, hitTestTransform, context);

            if (command.UseGpuTransforms)
            {
                for (int index = vectorStart;
                     index < _vectorVerticesList.Count;
                     index++)
                {
                    VectorVertex vertex = _vectorVerticesList[index];
                    vertex.ShapeType += 100f;
                    _vectorVerticesList[index] = vertex;
                }

                for (int index = textStart;
                     index < _textVerticesList.Count;
                     index++)
                {
                    GlyphInstance vertex = _textVerticesList[index];
                    vertex.ScaleBoldItalicUseMvp.W =
                        ForceTextUseMvp(vertex.ScaleBoldItalicUseMvp.W);
                    _textVerticesList[index] = vertex;
                }
            }
        }
        finally
        {
            _useGpuTransformsActive = savedUseGpuTransformsActive;
            _cameraViewMatrix = savedCameraViewMatrix;
        }
    }

    private static Matrix4x4 ResolveHitTestTransform(
        in RenderCommand command,
        in Matrix4x4 globalTransform,
        in Matrix4x4 activeTransform)
    {
        if (!command.UseGpuTransforms)
        {
            return activeTransform;
        }

        var lateTransform = command.CameraView * globalTransform;
        return command.Type != RenderCommandType.DrawPath &&
            command.Transform != default
                ? command.Transform * lateTransform
                : lateTransform;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CompileExtensionCommand(
        IRenderDataProvider? provider,
        RenderCommand command,
        Matrix4x4 activeTransform)
    {
        var pipeline = GetExtension(command.ExtensionId);
        if (pipeline == null)
            return;

        CommitPendingDrawCalls();
        RenderCommand localCommand = command;
        pipeline.Compile(
            this,
            provider,
            activeTransform,
            ref localCommand);
        _drawCalls.Add(new CompositorDrawCall
        {
            Type = DrawCallType.Extension,
            ExtensionId = localCommand.ExtensionId,
            IntParam = localCommand.IntParam,
            FloatParam = localCommand.FloatParam,
            DataParam = localCommand.DataParam,
            Texture = localCommand.Texture,
            TextureSamplingMode = localCommand.TextureSamplingMode,
            HasImageEffect = localCommand.HasImageEffect,
            ImageEffect = localCommand.ResolveImageEffect(provider),
            PointBufferOffset = (int)_pendingVectorStart,
            PointBufferCount =
                (int)((uint)_vectorIndicesList.Count - _pendingVectorStart),
            DoubleBufferOffset = localCommand.DoubleBufferOffset,
            DoubleBufferCount = localCommand.DoubleBufferCount,
            WeightBufferOffset = localCommand.WeightBufferOffset,
            WeightBufferCount = localCommand.WeightBufferCount,
            FloatBufferOffset = localCommand.FloatBufferOffset,
            FloatBufferCount = localCommand.FloatBufferCount,
            StaticBuffer = localCommand.StaticBuffer,
            Brush = localCommand.Brush,
            Pen = localCommand.Pen,
            Path = localCommand.Path,
            // The command transform was already composed into activeTransform
            // before the extension compiled. Retaining it again here would make
            // transform-consuming render pipelines (notably StaticDxf) apply it twice.
            Transform = activeTransform,
            LineThicknessOrRadius = localCommand.RadiusX,
            Scale = localCommand.Scale,
            Translate = localCommand.Translate,
            Color = ResolveDrawCallBrushColor(localCommand.Brush),
            ClipRect = _activeClipRect,
            MaskTexture = _maskStack.Count > 0
                ? _maskStack.Peek().Texture
                : null,
            MaskBindGroupOverride = GetActiveMaskBindGroupOverride(),
            BlendMode = _activeBlendMode
        });
        _pendingVectorStart = (uint)_vectorIndicesList.Count;
        _pendingTextStart = (uint)_textVerticesList.Count;
    }

    private bool IsLocalRenderOutsideActiveClip(Visual node, Matrix4x4 transform)
    {
        // Static/offscreen compilation may replay under a different viewport later and
        // therefore must retain the complete command stream.
        bool canCullByRenderRect = _hasRenderCullRect &&
            (!Options.EnableGpuHitTesting || _suspendHitTestCacheWrites);
        if ((!_activeClipRect.HasValue && !canCullByRenderRect) || ActiveCompilationContext != null)
        {
            return false;
        }

        Rect? localBounds = node.LocalRenderBounds;
        if (!localBounds.HasValue ||
            !IsFiniteAffine2D(transform) ||
            !IsFiniteRect(localBounds.Value))
        {
            return false;
        }

        Rect bounds = localBounds.Value;
        Vector2 p0 = Vector2.Transform(new Vector2(bounds.X, bounds.Y), transform);
        Vector2 p1 = Vector2.Transform(new Vector2(bounds.X + bounds.Width, bounds.Y), transform);
        Vector2 p2 = Vector2.Transform(new Vector2(bounds.X, bounds.Y + bounds.Height), transform);
        Vector2 p3 = Vector2.Transform(new Vector2(bounds.X + bounds.Width, bounds.Y + bounds.Height), transform);
        float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
        float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
        float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
        float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));

        if (_activeClipRect is { } clip)
        {
            float clipRight = clip.X + clip.Width;
            float clipBottom = clip.Y + clip.Height;
            if (maxX <= clip.X || minX >= clipRight || maxY <= clip.Y || minY >= clipBottom)
            {
                return true;
            }
        }

        if (canCullByRenderRect)
        {
            Rect cull = _renderCullRect;
            float cullRight = cull.X + cull.Width;
            float cullBottom = cull.Y + cull.Height;
            if (maxX <= cull.X || minX >= cullRight || maxY <= cull.Y || minY >= cullBottom)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsFiniteAffine2D(Matrix4x4 transform)
    {
        const float epsilon = 0.0001f;
        return float.IsFinite(transform.M11) &&
               float.IsFinite(transform.M12) &&
               float.IsFinite(transform.M21) &&
               float.IsFinite(transform.M22) &&
               float.IsFinite(transform.M41) &&
               float.IsFinite(transform.M42) &&
               MathF.Abs(transform.M13) <= epsilon &&
               MathF.Abs(transform.M14) <= epsilon &&
               MathF.Abs(transform.M23) <= epsilon &&
               MathF.Abs(transform.M24) <= epsilon &&
               MathF.Abs(transform.M31) <= epsilon &&
               MathF.Abs(transform.M32) <= epsilon &&
               MathF.Abs(transform.M34) <= epsilon &&
               MathF.Abs(transform.M44 - 1f) <= epsilon;
    }

    private static bool IsFiniteInvertibleAffine2D(Matrix4x4 transform)
    {
        if (!IsFiniteAffine2D(transform))
        {
            return false;
        }

        var determinant = transform.M11 * transform.M22 -
            transform.M12 * transform.M21;
        return float.IsFinite(determinant) && determinant != 0f;
    }

    private static float GetAnalyticPrimitiveLocalAntialiasPadding(Matrix4x4 transform)
    {
        if (!TransformMetrics.TryGetStrokeScales(
                transform,
                out _,
                out var minimumScale))
        {
            // Retain the established fill behavior for invalid or collapsed
            // transforms. Stroke validation remains independently fail-closed.
            return AnalyticPrimitiveAntialiasPaddingPixels;
        }

        var localPadding = AnalyticPrimitiveAntialiasPaddingPixels / minimumScale;
        return float.IsFinite(localPadding) && localPadding > 0f
            ? localPadding
            : AnalyticPrimitiveAntialiasPaddingPixels;
    }

    private static bool IsFiniteRect(Rect rect) =>
        float.IsFinite(rect.X) &&
        float.IsFinite(rect.Y) &&
        float.IsFinite(rect.Width) &&
        float.IsFinite(rect.Height) &&
        rect.Width >= 0f &&
        rect.Height >= 0f;

    private void AddVisualHitTestBounds(Visual node, Matrix4x4 globalTransform)
    {
        if (!Options.EnableGpuHitTesting ||
            _suspendHitTestCacheWrites ||
            node is ISourceGeometryHitTestCommands ||
            node.HitTestId == 0 ||
            node.Size.X <= 0f ||
            node.Size.Y <= 0f)
        {
            return;
        }

        _hitTestCacheBuilder.AddCommand(
            new RenderCommand
            {
                Type = RenderCommandType.DrawTexture,
                Rect = new Rect(Vector2.Zero, node.Size)
            },
            globalTransform,
            node.HitTestId);
    }

    private void CompilePicture(
        GpuPicture? picture,
        Matrix4x4 globalTransform,
        Matrix4x4? hitTestGlobalTransform = null)
    {
        if (picture == null) return;
        if (TryReplayRetainedCompositionPicture(
                picture,
                globalTransform,
                out RetainedPictureObservation? retainedPictureObservation))
        {
            return;
        }
        bool captureRetainedPicture =
            TryBeginRetainedCompositionPicture(
                retainedPictureObservation,
                out IncrementalScenePageBoundary retainedPictureBoundary);
        try
        {
        var retainedHitTestTransform = hitTestGlobalTransform ?? globalTransform;
        var commands = picture.RetainedCommands;
        PreparePictureLayerCaches(commands);
        for (var commandIndex = 0; commandIndex < commands.Length; commandIndex++)
        {
            var cmd = commands[commandIndex];
            int vectorStart = _vectorVerticesList.Count;
            int textStart = _textVerticesList.Count;
            var activeTransform = cmd.UseGpuTransforms
                ? Matrix4x4.Identity
                : globalTransform;
            if (cmd.Type != RenderCommandType.DrawPath)
            {
                activeTransform = (cmd.Transform == default) ? activeTransform : cmd.Transform * activeTransform;
            }
            var hitTestTransform = cmd.UseGpuTransforms
                ? ResolveHitTestTransform(
                    cmd,
                    globalTransform,
                    activeTransform)
                : cmd.Type != RenderCommandType.DrawPath &&
                    cmd.Transform != default
                        ? cmd.Transform * retainedHitTestTransform
                        : retainedHitTestTransform;

            var brushTransform = cmd.Type == RenderCommandType.DrawPath && cmd.Transform != default
                ? cmd.Transform * activeTransform
                : activeTransform;
            if (!UsesLocalBrushCoordinates(cmd.Type))
            {
                TransformCommandBrushes(ref cmd, brushTransform);
            }
            else
            {
                if (cmd.Type == RenderCommandType.DrawPath)
                {
                    TransformCommandPenBrush(ref cmd, brushTransform);
                }
            }

            bool savedUseGpuTransformsActive = _useGpuTransformsActive;
            Matrix4x4 savedCameraViewMatrix = _cameraViewMatrix;

            if (cmd.UseGpuTransforms)
            {
                _useGpuTransformsActive = true;
                _cameraViewMatrix = cmd.CameraView * globalTransform;
                _hasGpuTransformsInFrame = true;
                _gpuTransformsCameraView = cmd.CameraView * globalTransform;
            }

            AddHitTestStateCommand(cmd, hitTestTransform);

            switch (cmd.Type)
            {
                case RenderCommandType.DrawRect:
                    CompileRectCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawPath:
                    CompilePathCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawHatch:
                    CompileHatchCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawAcisSolid:
                    CompileAcisCommand(picture, cmd, activeTransform);
                    break;
                case RenderCommandType.DrawText:
                    CompileTextCommand(cmd, null, activeTransform);
                    break;
                case RenderCommandType.DrawTexture:
                    CompileTextureCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.PushGeometryClip:
                    if (cmd.Path != null) PushGeometryClipValue(cmd.Path, activeTransform);
                    break;
                case RenderCommandType.PopGeometryClip:
                    PopClipRect();
                    break;
                case RenderCommandType.PushOpacityMask:
                    if (cmd.Picture != null)
                        PushOpacityMaskValue(cmd.Picture, cmd.Rect, activeTransform);
                    else if (cmd.Path != null && cmd.Pen != null)
                        PushOpacityMaskValue(
                            cmd.Path,
                            cmd.Pen,
                            cmd.Rect,
                            activeTransform,
                            cmd.IsPenThicknessLocal,
                            cmd.Transform,
                            cmd.GeometryCache,
                            cmd.IsEdgeAliased);
                    else if (cmd.Brush != null)
                        PushOpacityMaskValue(cmd.Brush, cmd.Rect, activeTransform);
                    break;
                case RenderCommandType.PopOpacityMask:
                    PopOpacityMaskValue();
                    break;
                case RenderCommandType.PushBlendMode:
                    CommitPendingDrawCalls();
                    _blendModeStack.Push(_activeBlendMode);
                    _activeBlendMode = (GpuBlendMode)cmd.IntParam;
                    break;
                case RenderCommandType.PopBlendMode:
                    CommitPendingDrawCalls();
                    if (_blendModeStack.Count > 0) _activeBlendMode = _blendModeStack.Pop();
                    else _activeBlendMode = GpuBlendMode.SrcOver;
                    break;
                case RenderCommandType.PushClip:
                    PushClipRect(cmd.Rect, activeTransform);
                    break;
                case RenderCommandType.PopClip:
                    PopClipRect();
                    break;
                case RenderCommandType.PushOpacity:
                    PushOpacityValue(cmd.FontSize);
                    break;
                case RenderCommandType.PopOpacity:
                    PopOpacityValue();
                    break;
                case RenderCommandType.DrawLine:
                    CompileLineCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawLine3D:
                    CompileLine3DCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawEllipse:
                    CompileEllipseCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawDotGrid:
                    CompileDotGridCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawDeviceDotGrid:
                    CompileDeviceDotGridCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawCircle:
                    CompileCircleCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawRoundedRect:
                    CompileRoundedRectCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawBezier:
                    CompileBezierCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawCubicBezier:
                    CompileCubicBezierCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawPolyline:
                    CompilePolylineCommand(picture, cmd, activeTransform);
                    break;
                case RenderCommandType.DrawSpline:
                    CompileSplineCommand(picture, cmd, activeTransform);
                    break;
                case RenderCommandType.FillTriangle:
                    CompileFillTriangleCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawVertexMesh:
                    CompileVertexMeshCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawPointBatch:
                    CompilePointBatchCommand(picture, cmd, activeTransform);
                    break;
                case RenderCommandType.FillQuad:
                    CompileFillQuadCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawExtension:
                    {
                        var pipeline = GetExtension(cmd.ExtensionId);
                        if (pipeline != null)
                        {
                            CommitPendingDrawCalls();
                            var localCmd = cmd;
                            pipeline.Compile(this, picture, activeTransform, ref localCmd);
                            _drawCalls.Add(new CompositorDrawCall
                            {
                                Type = DrawCallType.Extension,
                                ExtensionId = localCmd.ExtensionId,
                                IntParam = localCmd.IntParam,
                                FloatParam = localCmd.FloatParam,
                                DataParam = localCmd.DataParam,
                                Texture = localCmd.Texture,
                                TextureSamplingMode = localCmd.TextureSamplingMode,
                                HasImageEffect = localCmd.HasImageEffect,
                                ImageEffect = localCmd.ResolveImageEffect(picture),
                                PointBufferOffset = (int)_pendingVectorStart,
                                PointBufferCount = (int)((uint)_vectorIndicesList.Count - _pendingVectorStart),
                                DoubleBufferOffset = localCmd.DoubleBufferOffset,
                                DoubleBufferCount = localCmd.DoubleBufferCount,
                                WeightBufferOffset = localCmd.WeightBufferOffset,
                                WeightBufferCount = localCmd.WeightBufferCount,
                                FloatBufferOffset = localCmd.FloatBufferOffset,
                                FloatBufferCount = localCmd.FloatBufferCount,
                                StaticBuffer = localCmd.StaticBuffer,
                                Brush = localCmd.Brush,
                                Pen = localCmd.Pen,
                                Path = localCmd.Path,
                                // activeTransform already includes cmd.Transform.
                                Transform = activeTransform,
                                LineThicknessOrRadius = localCmd.RadiusX,
                                Scale = localCmd.Scale,
                                Translate = localCmd.Translate,
                                Color = ResolveDrawCallBrushColor(localCmd.Brush),
                                ClipRect = _activeClipRect,
                                MaskTexture = _maskStack.Count > 0 ? _maskStack.Peek().Texture : null,
                                MaskBindGroupOverride = GetActiveMaskBindGroupOverride(),
                                BlendMode = _activeBlendMode
                            });
                            _pendingVectorStart = (uint)_vectorIndicesList.Count;
                            _pendingTextStart = (uint)_textVerticesList.Count;
                        }
                    }
                    break;
                case RenderCommandType.DrawGpuLineSeries:
                    CompileGpuLineSeriesCommand(picture, cmd, activeTransform);
                    break;
                case RenderCommandType.DrawGpuScatterSeries:
                    CompileGpuScatterSeriesCommand(picture, cmd, activeTransform);
                    break;
                case RenderCommandType.DrawPicture:
                    CompilePicture(
                        cmd.Picture,
                        activeTransform,
                        hitTestTransform);
                    break;
                case RenderCommandType.DrawVisual:
                    CompileEmbeddedVisual(cmd.Visual, activeTransform);
                    break;
                case RenderCommandType.DrawGlyphRun:
                    CompileGlyphRunCommand(cmd, activeTransform);
                    break;
                case RenderCommandType.DrawHintedGlyphs:
                    CompileHintedGlyphCommand(cmd, activeTransform);
                    break;
            }

            AddHitTestDrawCommand(cmd, hitTestTransform, picture);

            if (cmd.UseGpuTransforms)
            {
                for (int i = vectorStart; i < _vectorVerticesList.Count; i++)
                {
                    var v = _vectorVerticesList[i];
                    v.ShapeType += 100f;
                    _vectorVerticesList[i] = v;
                }
                for (int i = textStart; i < _textVerticesList.Count; i++)
                {
                    var v = _textVerticesList[i];
                    v.ScaleBoldItalicUseMvp.W = ForceTextUseMvp(v.ScaleBoldItalicUseMvp.W);
                    _textVerticesList[i] = v;
                }
            }

            _useGpuTransformsActive = savedUseGpuTransformsActive;
            _cameraViewMatrix = savedCameraViewMatrix;
        }
        }
        finally
        {
            if (captureRetainedPicture)
            {
                CompleteRetainedCompositionPicture(
                    picture,
                    globalTransform,
                    retainedPictureBoundary);
            }
        }
    }

    private void PreparePictureLayerCaches(
        GpuPictureCommandCollection commands)
    {
        // Retained effect and layer textures are render tasks, not ordered
        // display-list draws. Materialize them before accumulating picture
        // geometry so a nested offscreen submission never splits the main
        // texture stream.
        ReadOnlySpan<Visual> embeddedVisuals = commands.EmbeddedVisuals;
        for (var visualIndex = 0;
             visualIndex < embeddedVisuals.Length;
             visualIndex++)
        {
            Visual visual = embeddedVisuals[visualIndex];
            if (visual is OwnedShaderEffectRecording ownedShader)
            {
                PrepareOwnedShaderEffect(ownedShader);
                continue;
            }
            if (visual.Effect != null &&
                !_elementsRenderingEffects.Contains(visual))
            {
                PrepareEffectTexture(visual);
                continue;
            }

            if (UsesLayerCache(visual) &&
                !_elementsRenderingLayers.Contains(visual))
            {
                EnsureLayerTexture(visual);
            }
        }
    }

    private void CompileEmbeddedVisual(Visual? visual, Matrix4x4 parentTransform)
    {
        if (visual == null)
        {
            return;
        }

        if (!_embeddedVisualsBeingCompiled.Add(visual))
        {
            throw new InvalidOperationException(
                "A retained visual subtree cannot recursively embed itself.");
        }

        try
        {
            if (visual is OwnedShaderEffectRecording ownedShader)
            {
                TrackEmbeddedVisual(visual);
                CompileOwnedShaderEffect(ownedShader, parentTransform);
                return;
            }
            // Live cached sources can replace their recording here. Track the
            // resulting version, not the pre-capture version, so the next stable
            // frame does not incur a synthetic embedded-visual cache miss.
            visual.PrepareLayerCache();
            TrackEmbeddedVisual(visual);

            CompileVisualTree(visual, parentTransform);
        }
        finally
        {
            _embeddedVisualsBeingCompiled.Remove(visual);
        }
    }

    private void TrackEmbeddedVisual(Visual visual)
    {
        for (int i = 0; i < _embeddedVisualsInFrame.Count; i++)
            if (ReferenceEquals(_embeddedVisualsInFrame[i].Visual, visual))
                return;
        _embeddedVisualsInFrame.Add(new CompiledVisualVersion(visual, visual.ChangeVersion));
    }

    private static void TransformCommandBrushes(
        ref RenderCommand command,
        Matrix4x4 commandTransform)
    {
        if (!Matrix4x4.Invert(commandTransform, out var inverseCommandTransform))
        {
            return;
        }

        command.Brush = TransformCommandBrush(command.Brush, inverseCommandTransform);
        if (command.Pen != null)
        {
            var transformedPenBrush = TransformCommandBrush(command.Pen.Brush, inverseCommandTransform);
            if (ReferenceEquals(transformedPenBrush, command.Pen.Brush))
            {
                return;
            }

            command.Pen = new Pen(
                transformedPenBrush!,
                command.Pen.Thickness,
                command.Pen.LineJoin,
                command.Pen.MiterLimit,
                command.Pen.StartLineCap,
                command.Pen.EndLineCap,
                command.Pen.DashCap,
                command.Pen.DashArray,
                command.Pen.DashOffset,
                command.Pen.StrokeTransformMode)
            {
                ClipMiterAtLimit = command.Pen.ClipMiterAtLimit,
                UseWpfJoinSemantics = command.Pen.UseWpfJoinSemantics
            };
        }
    }

    private static bool UsesLocalBrushCoordinates(RenderCommandType commandType)
    {
        return commandType is
            RenderCommandType.DrawRect or
            RenderCommandType.DrawEllipse or
            RenderCommandType.DrawDotGrid or
            RenderCommandType.DrawDeviceDotGrid or
            RenderCommandType.DrawCircle or
            RenderCommandType.DrawRoundedRect or
            RenderCommandType.DrawPath or
            RenderCommandType.DrawHintedGlyphs or
            RenderCommandType.DrawPointBatch;
    }

    private static void TransformCommandPenBrush(ref RenderCommand command, Matrix4x4 commandTransform)
    {
        if (command.Pen == null || !Matrix4x4.Invert(commandTransform, out var inverseCommandTransform))
        {
            return;
        }

        var transformedPenBrush = TransformCommandBrush(command.Pen.Brush, inverseCommandTransform);
        if (ReferenceEquals(transformedPenBrush, command.Pen.Brush))
        {
            return;
        }

        command.Pen = new Pen(
            transformedPenBrush!,
            command.Pen.Thickness,
            command.Pen.LineJoin,
            command.Pen.MiterLimit,
            command.Pen.StartLineCap,
            command.Pen.EndLineCap,
            command.Pen.DashCap,
            command.Pen.DashArray,
            command.Pen.DashOffset,
            command.Pen.StrokeTransformMode)
        {
            ClipMiterAtLimit = command.Pen.ClipMiterAtLimit,
            UseWpfJoinSemantics = command.Pen.UseWpfJoinSemantics
        };
    }

    private static Brush? TransformCommandBrush(Brush? brush, Matrix4x4 inverseCommandTransform)
    {
        // Picture replay commonly reaches this path with the identity visual
        // transform. Preserve the immutable brush reference in that case: a
        // gradient/pen clone per command would otherwise allocate O(C) on
        // every stable frame for C retained commands.
        if (inverseCommandTransform == Matrix4x4.Identity)
        {
            return brush;
        }

        return brush switch
        {
            LinearGradientBrush linear => new LinearGradientBrush(linear.StartPoint, linear.EndPoint, linear.Stops)
            {
                Opacity = linear.Opacity,
                SpreadMethod = linear.SpreadMethod,
                ColorInterpolationMode = linear.ColorInterpolationMode,
                CoordinateTransform = inverseCommandTransform * linear.CoordinateTransform
            },
            RadialGradientBrush radial => new RadialGradientBrush(
                radial.Center,
                radial.GradientOrigin,
                radial.RadiusX,
                radial.RadiusY,
                radial.Stops)
            {
                Opacity = radial.Opacity,
                SpreadMethod = radial.SpreadMethod,
                ColorInterpolationMode = radial.ColorInterpolationMode,
                CoordinateTransform = inverseCommandTransform * radial.CoordinateTransform
            },
            PathGradientBrush pathGradient => ClonePathGradientBrush(
                pathGradient,
                inverseCommandTransform * pathGradient.CoordinateTransform),
            TwoPointConicalGradientBrush conical => new TwoPointConicalGradientBrush(
                conical.StartCenter,
                conical.StartRadius,
                conical.EndCenter,
                conical.EndRadius,
                conical.Stops)
            {
                Opacity = conical.Opacity,
                SpreadMethod = conical.SpreadMethod,
                ColorInterpolationMode = conical.ColorInterpolationMode,
                CoordinateTransform = inverseCommandTransform * conical.CoordinateTransform
            },
            SweepGradientBrush sweep => new SweepGradientBrush(sweep.Center, sweep.Stops)
            {
                Opacity = sweep.Opacity,
                StartAngle = sweep.StartAngle,
                EndAngle = sweep.EndAngle,
                SpreadMethod = sweep.SpreadMethod,
                ColorInterpolationMode = sweep.ColorInterpolationMode,
                CoordinateTransform = inverseCommandTransform * sweep.CoordinateTransform
            },
            PerlinNoiseBrush perlin => new PerlinNoiseBrush(
                perlin.IsTurbulence,
                perlin.BaseFrequency,
                perlin.NumOctaves,
                perlin.Seed,
                perlin.TileSize)
            {
                Opacity = perlin.Opacity,
                CoordinateTransform = inverseCommandTransform * perlin.CoordinateTransform
            },
            HatchPatternBrush hatch => new HatchPatternBrush(
                hatch.Angle,
                hatch.Spacing,
                hatch.Thickness,
                hatch.Color)
            {
                Opacity = hatch.Opacity,
                CoordinateTransform = inverseCommandTransform * hatch.CoordinateTransform
            },
            CrossHatchBrush crossHatch => new CrossHatchBrush(
                crossHatch.Angle,
                crossHatch.Spacing,
                crossHatch.Thickness,
                crossHatch.Color)
            {
                Opacity = crossHatch.Opacity,
                CoordinateTransform = inverseCommandTransform * crossHatch.CoordinateTransform
            },
            HatchPatternSetBrush hatchSet => new HatchPatternSetBrush(
                hatchSet.Families.Span,
                hatchSet.Dashes.Span,
                hatchSet.Thickness,
                hatchSet.Color)
            {
                Opacity = hatchSet.Opacity,
                CoordinateTransform = inverseCommandTransform * hatchSet.CoordinateTransform
            },
            _ => brush
        };
    }

    private void CompileRectCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        if (cmd.Brush is GpuTextureBrush textureBrush)
        {
            CompileTextureBrushRectangle(textureBrush, cmd.Rect, transform);
            if (!IsRenderableStroke(cmd.Pen))
                return;
            cmd.Brush = null;
        }

        bool hasFill = cmd.Brush != null;
        var stroke = ResolveStrokeCompileState(cmd, transform);
        bool hasPathStroke = stroke.IsValid && (cmd.Pen!.HasDashPattern || cmd.Pen.UseWpfJoinSemantics);
        bool hasStroke = stroke.IsValid && !hasPathStroke;
        bool useSolidRectPipeline = ActiveCompilationContext == null &&
            (!hasFill || cmd.Brush is SolidColorBrush) &&
            (!hasStroke || cmd.Pen!.Brush is SolidColorBrush) &&
            (!hasStroke || (!stroke.IsHairline && !stroke.IsFixedDevice));
        SwitchBatch(useSolidRectPipeline ? BatchType.SolidRect : BatchType.Vector);
        int startIndex = _vectorVerticesList.Count;
        var r = cmd.Rect;
        float wHalf = r.Width / 2f;
        float hHalf = r.Height / 2f;
        var shapeSize = new Vector2(r.Width, r.Height);
        var rectShapeType = EncodeShapeType(cmd, 0f);
        var antialiasPadding = GetAnalyticPrimitiveLocalAntialiasPadding(transform);

        if (cmd.Brush != null)
        {
            float pad = antialiasPadding;
            var f0_pos = Vector2.Transform(new Vector2(r.X - pad, r.Y - pad), transform);
            var f1_pos = Vector2.Transform(new Vector2(r.X + r.Width + pad, r.Y - pad), transform);
            var f2_pos = Vector2.Transform(new Vector2(r.X + r.Width + pad, r.Y + r.Height + pad), transform);
            var f3_pos = Vector2.Transform(new Vector2(r.X - pad, r.Y + r.Height + pad), transform);

            float bIdx = useSolidRectPipeline ? 0f : RegisterBrush(cmd.Brush);
            var solidColor = (cmd.Brush is SolidColorBrush solid) ? solid.Color : new Vector4(r.X + wHalf, r.Y + hHalf, 0f, 0f);
            if (useSolidRectPipeline)
            {
                solidColor.W *= cmd.Brush.Opacity * _activeOpacity;
            }

            uint idxStart = (uint)_vectorVerticesList.Count;

            int originalVertexCount = _vectorVerticesList.Count;
            CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + 4);
            var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, 4);

            vertexSpan[0] = new VectorVertex(f0_pos, solidColor, new Vector2(-wHalf - pad, -hHalf - pad), bIdx, shapeSize, 0f, 0f, rectShapeType);
            vertexSpan[1] = new VectorVertex(f1_pos, solidColor, new Vector2(wHalf + pad, -hHalf - pad), bIdx, shapeSize, 0f, 0f, rectShapeType);
            vertexSpan[2] = new VectorVertex(f2_pos, solidColor, new Vector2(wHalf + pad, hHalf + pad), bIdx, shapeSize, 0f, 0f, rectShapeType);
            vertexSpan[3] = new VectorVertex(f3_pos, solidColor, new Vector2(-wHalf - pad, hHalf + pad), bIdx, shapeSize, 0f, 0f, rectShapeType);

            int originalIndexCount = _vectorIndicesList.Count;
            CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + 6);
            var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, 6);

            indexSpan[0] = idxStart;
            indexSpan[1] = idxStart + 1;
            indexSpan[2] = idxStart + 2;
            indexSpan[3] = idxStart;
            indexSpan[4] = idxStart + 2;
            indexSpan[5] = idxStart + 3;
        }

        if (hasStroke)
        {
            var pen = cmd.Pen!;
            float pad = stroke.LocalBoundsThickness / 2f + antialiasPadding;
            var p0_pos = Vector2.Transform(new Vector2(r.X - pad, r.Y - pad), transform);
            var p1_pos = Vector2.Transform(new Vector2(r.X + r.Width + pad, r.Y - pad), transform);
            var p2_pos = Vector2.Transform(new Vector2(r.X + r.Width + pad, r.Y + r.Height + pad), transform);
            var p3_pos = Vector2.Transform(new Vector2(r.X - pad, r.Y + r.Height + pad), transform);

            float penBrushIdx = useSolidRectPipeline ? 0f : RegisterBrush(pen.Brush);
            var penSolidColor = (pen.Brush is SolidColorBrush solidPen) ? solidPen.Color : new Vector4(r.X + wHalf, r.Y + hHalf, 0f, 0f);
            if (useSolidRectPipeline)
            {
                penSolidColor.W *= pen.Brush.Opacity * _activeOpacity;
            }

            uint idxStart = (uint)_vectorVerticesList.Count;

            int originalVertexCount = _vectorVerticesList.Count;
            CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + 4);
            var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, 4);

            float shaderThickness = stroke.IsFixedDevice
                ? stroke.EncodedThickness
                : stroke.RetainedThickness;
            vertexSpan[0] = new VectorVertex(p0_pos, penSolidColor, new Vector2(-wHalf - pad, -hHalf - pad), penBrushIdx, shapeSize, 0f, shaderThickness, rectShapeType);
            vertexSpan[1] = new VectorVertex(p1_pos, penSolidColor, new Vector2(wHalf + pad, -hHalf - pad), penBrushIdx, shapeSize, 0f, shaderThickness, rectShapeType);
            vertexSpan[2] = new VectorVertex(p2_pos, penSolidColor, new Vector2(wHalf + pad, hHalf + pad), penBrushIdx, shapeSize, 0f, shaderThickness, rectShapeType);
            vertexSpan[3] = new VectorVertex(p3_pos, penSolidColor, new Vector2(-wHalf - pad, hHalf + pad), penBrushIdx, shapeSize, 0f, shaderThickness, rectShapeType);

            int originalIndexCount = _vectorIndicesList.Count;
            CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + 6);
            var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, 6);

            indexSpan[0] = idxStart;
            indexSpan[1] = idxStart + 1;
            indexSpan[2] = idxStart + 2;
            indexSpan[3] = idxStart;
            indexSpan[4] = idxStart + 2;
            indexSpan[5] = idxStart + 3;
        }

        if (_activeClipRect.HasValue)
        {
            var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
            for (int i = startIndex; i < vertices.Length; i++)
            {
                var v = vertices[i];
                v.Position = ClampToClip(v.Position);
                vertices[i] = v;
            }
        }

        if (hasPathStroke)
        {
            var strokePath = cmd.GeometryCache?.StrokePath ??
                RenderCommandGeometryCache.CreatePrimitiveStrokePath(cmd);
            if (strokePath != null)
            {
                CompileRetainedStrokePath(cmd, strokePath, stroke, transform);
            }
        }
    }

    private void CompileTextureBrushRectangle(
        GpuTextureBrush brush,
        Rect clipBounds,
        Matrix4x4 transform)
    {
        if (!brush.TryCreateTextureCommand(
                clipBounds,
                out RenderCommand textureCommand))
        {
            throw new NotSupportedException(
                "The retained texture brush requires a live texture, finite positive extents, and a positive axis-preserving transform.");
        }

        if (brush.ExtendToFillBounds)
        {
            CompileTextureCommand(textureCommand, transform);
            return;
        }

        PushClipRect(clipBounds, transform);
        try
        {
            CompileTextureCommand(
                textureCommand,
                textureCommand.Transform * transform);
        }
        finally
        {
            PopClipRect();
        }
    }


    private static float GetSubpixelPhase(float value)
    {
        return float.IsFinite(value) ? value - MathF.Floor(value) : 0f;
    }

    private static float QuantizeVectorGlyphPhase(float value)
    {
        if (!float.IsFinite(value))
        {
            return 0f;
        }

        var quantized = MathF.Round(value * VectorGlyphSubpixelPhaseGrid) /
            VectorGlyphSubpixelPhaseGrid;
        return quantized >= 1f ? 0f : quantized;
    }

    private bool TryCompileDirectRoundedRectanglePathFill(
        RenderCommand command,
        Matrix4x4 transform)
    {
        if (command.Path == null || command.Brush == null || command.UseVectorGlyphRendering ||
            !TryReadDirectRoundedRectanglePath(
                command.Path,
                out DirectRoundedRectangleContour outer,
                out DirectRoundedRectangleContour inner,
                out bool hasInner))
        {
            return false;
        }

        bool hasRoundedCorners = HasAnyRoundedCorners(outer) ||
            (hasInner && HasAnyRoundedCorners(inner));
        if (!IsAxisAlignedClipTransform(transform) &&
            (hasInner || hasRoundedCorners))
        {
            return false;
        }

        if (!hasInner && !hasRoundedCorners)
        {
            if (_offscreenRenderDepth != 0)
            {
                // Picture/layer textures must retain the coverage raster that
                // is subsequently filtered at composition time.
                return false;
            }

            // A sharp canonical rectangle is exactly representable by the
            // existing one-quad rectangle shader on the final target. Retain
            // coverage-atlas rasterization for offscreen recorded paths:
            // materializing the SDF edge before a later texture filter changes
            // the two-stage coverage convolution and no longer matches Skia
            // picture-shader pixels. Reuse the quad only when it is the final
            // coverage evaluation, avoiding atlas residency for ordinary UI.
            RenderCommand rectangleCommand = command;
            rectangleCommand.Pen = null;
            rectangleCommand.Rect = new Rect(
                outer.Left,
                outer.Top,
                outer.Width,
                outer.Height);
            CompileRectCommand(rectangleCommand, transform);
            return true;
        }

        if (!hasInner && _offscreenRenderDepth == 0 && HasUniformCorners(outer))
        {
            // A single-contour rounded rectangle with one uniform circular radius
            // on all four corners compiles to a single rounded-box SDF quad with
            // no shared internal triangle edges, preventing coarse varying
            // interpolation gaps along diagonals while reducing vertex count.
            RenderCommand roundedCommand = command;
            roundedCommand.Pen = null;
            roundedCommand.Rect = new Rect(
                outer.Left,
                outer.Top,
                outer.Width,
                outer.Height);
            roundedCommand.RadiusX = outer.CornerRadii.X;
            roundedCommand.RadiusY = outer.CornerRadii.X;
            CompileRoundedRectCommand(roundedCommand, transform);
            return true;
        }

        // Algorithm: recognize the typed line/arc topology of a partial-corner
        // rounded rectangle, sample each quarter arc to a bounded device-space
        // chord error, then emit a balanced convex triangulation or an
        // outer/inner triangle band. Each triangle uses the existing analytic
        // edge-distance shader with deterministic ownership for shared edges,
        // so page-sized geometry does not reserve or rasterize a PathAtlas tile.
        // Time and temporary space are O(C), where C is the bounded contour size.
        int cornerSegmentCount = GetDirectRoundedCornerSegmentCount(outer, inner, hasInner, transform);
        int contourPointCount = 4 * (cornerSegmentCount + 1);
        Span<Vector2> outerPoints = stackalloc Vector2[contourPointCount];
        BuildDirectRoundedRectangleContour(outer, outerPoints, cornerSegmentCount);
        Span<Vector2> innerPoints = stackalloc Vector2[contourPointCount];
        if (hasInner)
        {
            BuildDirectRoundedRectangleContour(inner, innerPoints, cornerSegmentCount);
        }

        int outerPointCount = hasInner
            ? contourPointCount
            : CompactDirectRoundedContour(outerPoints);

        int triangleCapacity = hasInner
            ? contourPointCount * 2
            : Math.Max(0, outerPointCount - 2);
        int vertexStart = _vectorVerticesList.Count;
        int indexStart = _vectorIndicesList.Count;
        CollectionsMarshal.SetCount(_vectorVerticesList, vertexStart + triangleCapacity * 4);
        CollectionsMarshal.SetCount(_vectorIndicesList, indexStart + triangleCapacity * 6);
        Span<VectorVertex> vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
        Span<uint> indices = CollectionsMarshal.AsSpan(_vectorIndicesList);
        int currentVertexCount = vertexStart;
        int currentIndexCount = indexStart;
        float brushIndex = RegisterBrush(command.Brush);

        if (hasInner)
        {
            for (int pointIndex = 0; pointIndex < contourPointCount; pointIndex++)
            {
                int nextIndex = (pointIndex + 1) % contourPointCount;
                Vector2 outerStart = outerPoints[pointIndex];
                Vector2 outerEnd = outerPoints[nextIndex];
                Vector2 innerStart = innerPoints[pointIndex];
                Vector2 innerEnd = innerPoints[nextIndex];

                AppendDirectFillTriangleVertices(
                    vertices,
                    indices,
                    ref currentVertexCount,
                    ref currentIndexCount,
                    brushIndex,
                    outerStart,
                    outerEnd,
                    innerEnd,
                    exteriorEdgeMask: 1u,
                    ownedInternalEdgeMask: 4u,
                    transform,
                    command.IsEdgeAliased);
                AppendDirectFillTriangleVertices(
                    vertices,
                    indices,
                    ref currentVertexCount,
                    ref currentIndexCount,
                    brushIndex,
                    outerStart,
                    innerEnd,
                    innerStart,
                    exteriorEdgeMask: 2u,
                    ownedInternalEdgeMask: 4u,
                    transform,
                    command.IsEdgeAliased);
            }
        }
        else
        {
            AppendBalancedDirectFillTriangles(
                outerPoints[..outerPointCount],
                startIndex: 0,
                endIndex: outerPointCount - 1,
                vertices,
                indices,
                ref currentVertexCount,
                ref currentIndexCount,
                brushIndex,
                transform,
                command.IsEdgeAliased);
        }

        CollectionsMarshal.SetCount(_vectorVerticesList, currentVertexCount);
        CollectionsMarshal.SetCount(_vectorIndicesList, currentIndexCount);
        return currentVertexCount > vertexStart;
    }

    private static int CompactDirectRoundedContour(Span<Vector2> points)
    {
        int outputCount = 0;
        for (int inputIndex = 0; inputIndex < points.Length; inputIndex++)
        {
            Vector2 point = points[inputIndex];
            if (outputCount > 0 &&
                Vector2.DistanceSquared(points[outputCount - 1], point) <= StrokeEpsilon * StrokeEpsilon)
            {
                continue;
            }

            points[outputCount++] = point;
        }

        if (outputCount > 1 &&
            Vector2.DistanceSquared(points[0], points[outputCount - 1]) <= StrokeEpsilon * StrokeEpsilon)
        {
            outputCount--;
        }

        return outputCount;
    }

    private static void AppendBalancedDirectFillTriangles(
        ReadOnlySpan<Vector2> contourPoints,
        int startIndex,
        int endIndex,
        Span<VectorVertex> vertices,
        Span<uint> indices,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float brushIndex,
        Matrix4x4 transform,
        bool isEdgeAliased)
    {
        if (endIndex - startIndex < 2)
        {
            return;
        }

        // Algorithm: recursively split the convex contour at its midpoint. This
        // produces N-2 non-overlapping triangles with logarithmic diagonal depth,
        // avoiding the center fan's N large center-to-arc AABBs. Boundary edges
        // retain analytic AA; exactly one directed copy owns every internal edge.
        // Time is O(N), recursion space is O(log N), and output space is O(N).
        int middleIndex = startIndex + (endIndex - startIndex) / 2;
        GetDirectFillTriangleEdgeMasks(
            startIndex,
            middleIndex,
            endIndex,
            contourPoints.Length,
            out uint exteriorEdgeMask,
            out uint ownedInternalEdgeMask);
        AppendDirectFillTriangleVertices(
            vertices,
            indices,
            ref currentVertexCount,
            ref currentIndexCount,
            brushIndex,
            contourPoints[startIndex],
            contourPoints[middleIndex],
            contourPoints[endIndex],
            exteriorEdgeMask,
            ownedInternalEdgeMask,
            transform,
            isEdgeAliased);

        AppendBalancedDirectFillTriangles(
            contourPoints,
            startIndex,
            middleIndex,
            vertices,
            indices,
            ref currentVertexCount,
            ref currentIndexCount,
            brushIndex,
            transform,
            isEdgeAliased);
        AppendBalancedDirectFillTriangles(
            contourPoints,
            middleIndex,
            endIndex,
            vertices,
            indices,
            ref currentVertexCount,
            ref currentIndexCount,
            brushIndex,
            transform,
            isEdgeAliased);
    }

    private static void GetDirectFillTriangleEdgeMasks(
        int point0,
        int point1,
        int point2,
        int contourPointCount,
        out uint exteriorEdgeMask,
        out uint ownedInternalEdgeMask)
    {
        uint exterior = 0;
        uint ownedInternal = 0;
        ClassifyEdge(point0, point1, 1u);
        ClassifyEdge(point1, point2, 2u);
        ClassifyEdge(point2, point0, 4u);
        exteriorEdgeMask = exterior;
        ownedInternalEdgeMask = ownedInternal;

        void ClassifyEdge(int start, int end, uint bit)
        {
            bool isBoundary = (start + 1) % contourPointCount == end ||
                (end + 1) % contourPointCount == start;
            if (isBoundary)
            {
                exterior |= bit;
            }
            else if (start < end)
            {
                ownedInternal |= bit;
            }
        }
    }

    private static void AppendDirectFillTriangleVertices(
        Span<VectorVertex> vertices,
        Span<uint> indices,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float brushIndex,
        Vector2 p0,
        Vector2 p1,
        Vector2 p2,
        uint exteriorEdgeMask,
        uint ownedInternalEdgeMask,
        Matrix4x4 transform,
        bool isEdgeAliased)
    {
        Vector2 edge0 = p1 - p0;
        Vector2 edge1 = p2 - p0;
        float area = edge0.X * edge1.Y - edge0.Y * edge1.X;
        if (!float.IsFinite(area) || MathF.Abs(area) <= StrokeEpsilon)
        {
            return;
        }

        float scaleX = new Vector2(transform.M11, transform.M12).Length();
        float scaleY = new Vector2(transform.M21, transform.M22).Length();
        float minimumScale = MathF.Min(scaleX, scaleY);
        if (!float.IsFinite(minimumScale) || minimumScale <= StrokeEpsilon)
        {
            return;
        }

        float padding = 1.5f / minimumScale;
        Vector2 min = Vector2.Min(p0, Vector2.Min(p1, p2)) - new Vector2(padding);
        Vector2 max = Vector2.Max(p0, Vector2.Max(p1, p2)) + new Vector2(padding);
        if (!IsFinite(min) || !IsFinite(max))
        {
            return;
        }

        Vector2 position0 = Vector2.Transform(new Vector2(min.X, min.Y), transform);
        Vector2 position1 = Vector2.Transform(new Vector2(max.X, min.Y), transform);
        Vector2 position2 = Vector2.Transform(new Vector2(max.X, max.Y), transform);
        Vector2 position3 = Vector2.Transform(new Vector2(min.X, max.Y), transform);
        var firstPoints = new Vector4(p0.X, p0.Y, p1.X, p1.Y);
        float shapeType = EncodeShapeType(isEdgeAliased, TriangleSdfShapeType);
        uint vertexIndex = (uint)currentVertexCount;

        vertices[currentVertexCount++] = new VectorVertex(
            position0, firstPoints, new Vector2(min.X, min.Y), brushIndex, p2, exteriorEdgeMask, ownedInternalEdgeMask, shapeType);
        vertices[currentVertexCount++] = new VectorVertex(
            position1, firstPoints, new Vector2(max.X, min.Y), brushIndex, p2, exteriorEdgeMask, ownedInternalEdgeMask, shapeType);
        vertices[currentVertexCount++] = new VectorVertex(
            position2, firstPoints, new Vector2(max.X, max.Y), brushIndex, p2, exteriorEdgeMask, ownedInternalEdgeMask, shapeType);
        vertices[currentVertexCount++] = new VectorVertex(
            position3, firstPoints, new Vector2(min.X, max.Y), brushIndex, p2, exteriorEdgeMask, ownedInternalEdgeMask, shapeType);

        indices[currentIndexCount++] = vertexIndex;
        indices[currentIndexCount++] = vertexIndex + 1;
        indices[currentIndexCount++] = vertexIndex + 2;
        indices[currentIndexCount++] = vertexIndex;
        indices[currentIndexCount++] = vertexIndex + 2;
        indices[currentIndexCount++] = vertexIndex + 3;
    }

    private static void BuildDirectRoundedRectangleContour(
        DirectRoundedRectangleContour contour,
        Span<Vector2> points,
        int cornerSegmentCount)
    {
        int pointIndex = 0;
        AppendDirectRoundedCorner(
            points, ref pointIndex,
            contour.Left + contour.CornerRadii.X,
            contour.Top + contour.CornerRadii.X,
            contour.CornerRadii.X,
            MathF.PI,
            MathF.PI * 1.5f,
            cornerSegmentCount);
        AppendDirectRoundedCorner(
            points, ref pointIndex,
            contour.Right - contour.CornerRadii.Y,
            contour.Top + contour.CornerRadii.Y,
            contour.CornerRadii.Y,
            MathF.PI * 1.5f,
            MathF.PI * 2f,
            cornerSegmentCount);
        AppendDirectRoundedCorner(
            points, ref pointIndex,
            contour.Right - contour.CornerRadii.Z,
            contour.Bottom - contour.CornerRadii.Z,
            contour.CornerRadii.Z,
            0f,
            MathF.PI * 0.5f,
            cornerSegmentCount);
        AppendDirectRoundedCorner(
            points, ref pointIndex,
            contour.Left + contour.CornerRadii.W,
            contour.Bottom - contour.CornerRadii.W,
            contour.CornerRadii.W,
            MathF.PI * 0.5f,
            MathF.PI,
            cornerSegmentCount);
    }

    private static void AppendDirectRoundedCorner(
        Span<Vector2> points,
        ref int pointIndex,
        float centerX,
        float centerY,
        float radius,
        float startAngle,
        float endAngle,
        int cornerSegmentCount)
    {
        for (int segmentIndex = 0; segmentIndex <= cornerSegmentCount; segmentIndex++)
        {
            float t = segmentIndex / (float)cornerSegmentCount;
            float angle = startAngle + (endAngle - startAngle) * t;
            points[pointIndex++] = new Vector2(
                centerX + MathF.Cos(angle) * radius,
                centerY + MathF.Sin(angle) * radius);
        }
    }

    private static int GetDirectRoundedCornerSegmentCount(
        DirectRoundedRectangleContour outer,
        DirectRoundedRectangleContour inner,
        bool hasInner,
        Matrix4x4 transform)
    {
        float maximumRadius = MathF.Max(
            MathF.Max(outer.CornerRadii.X, outer.CornerRadii.Y),
            MathF.Max(outer.CornerRadii.Z, outer.CornerRadii.W));
        if (hasInner)
        {
            maximumRadius = MathF.Max(
                maximumRadius,
                MathF.Max(
                    MathF.Max(inner.CornerRadii.X, inner.CornerRadii.Y),
                    MathF.Max(inner.CornerRadii.Z, inner.CornerRadii.W)));
        }

        float deviceScale = MathF.Max(
            new Vector2(transform.M11, transform.M12).Length(),
            new Vector2(transform.M21, transform.M22).Length());
        float deviceRadius = maximumRadius * deviceScale;
        if (!float.IsFinite(deviceRadius) || deviceRadius <= DirectRoundedMaximumDeviceChordError)
        {
            return DirectRoundedMinimumCornerSegmentCount;
        }

        float cosine = 1f - DirectRoundedMaximumDeviceChordError / deviceRadius;
        float halfAngle = MathF.Acos(Math.Clamp(cosine, -1f, 1f));
        if (!float.IsFinite(halfAngle) || halfAngle <= StrokeEpsilon)
        {
            return DirectRoundedMaximumCornerSegmentCount;
        }

        int segmentCount = (int)MathF.Ceiling(MathF.PI / (4f * halfAngle));
        return Math.Clamp(
            segmentCount,
            DirectRoundedMinimumCornerSegmentCount,
            DirectRoundedMaximumCornerSegmentCount);
    }

    private static bool TryReadDirectRoundedRectanglePath(
        PathGeometry path,
        out DirectRoundedRectangleContour outer,
        out DirectRoundedRectangleContour inner,
        out bool hasInner)
    {
        outer = default;
        inner = default;
        hasInner = false;
        if (path.IsCombined)
        {
            if (path.Op != 0 ||
                path.PathA is not { IsCombined: false, Figures.Count: 1 } pathA ||
                path.PathB is not { IsCombined: false, Figures.Count: 1 } pathB ||
                !TryReadDirectRoundedRectangleContour(pathA.Figures[0], out outer) ||
                !TryReadDirectRoundedRectangleContour(pathB.Figures[0], out inner))
            {
                return false;
            }

            float combinedTolerance = GetDirectRoundedTolerance(outer.Width, outer.Height);
            if (!HasPartialRoundedCorners(outer) ||
                inner.Left < outer.Left - combinedTolerance ||
                inner.Top < outer.Top - combinedTolerance ||
                inner.Right > outer.Right + combinedTolerance ||
                inner.Bottom > outer.Bottom + combinedTolerance ||
                inner.Width <= combinedTolerance ||
                inner.Height <= combinedTolerance ||
                inner.Width >= outer.Width - combinedTolerance &&
                inner.Height >= outer.Height - combinedTolerance ||
                !DirectRoundedRectangleContainsContour(outer, inner, combinedTolerance))
            {
                outer = default;
                inner = default;
                return false;
            }

            hasInner = true;
            return true;
        }

        if (path.Figures.Count is < 1 or > 2 ||
            !TryReadDirectRoundedRectangleContour(path.Figures[0], out DirectRoundedRectangleContour first))
        {
            return false;
        }

        if (path.Figures.Count == 1)
        {
            outer = first;
            return true;
        }

        if (path.FillRule != FillRule.EvenOdd ||
            !TryReadDirectRoundedRectangleContour(path.Figures[1], out DirectRoundedRectangleContour second))
        {
            return false;
        }

        float firstArea = first.Width * first.Height;
        float secondArea = second.Width * second.Height;
        outer = firstArea >= secondArea ? first : second;
        inner = firstArea >= secondArea ? second : first;
        float tolerance = GetDirectRoundedTolerance(outer.Width, outer.Height);
        if (!HasPartialRoundedCorners(outer) ||
            inner.Left < outer.Left - tolerance ||
            inner.Top < outer.Top - tolerance ||
            inner.Right > outer.Right + tolerance ||
            inner.Bottom > outer.Bottom + tolerance ||
            inner.Width <= tolerance || inner.Height <= tolerance ||
            inner.Width >= outer.Width - tolerance && inner.Height >= outer.Height - tolerance ||
            !DirectRoundedRectangleContainsContour(outer, inner, tolerance))
        {
            return false;
        }

        hasInner = true;
        return true;
    }

    private static bool DirectRoundedRectangleContainsContour(
        DirectRoundedRectangleContour outer,
        DirectRoundedRectangleContour inner,
        float tolerance)
    {
        // A rounded rectangle is the intersection of its bounding box and the
        // tangent half-planes of its four circular corner arcs. For each outer
        // arc normal, the matching inner corner supplies the exact support point.
        // Comparing the two support functions over each normal quadrant proves
        // full convex-contour containment without sampling.
        return IsCornerSupportContained(
                new Vector2(outer.Left + outer.CornerRadii.X, outer.Top + outer.CornerRadii.X),
                outer.CornerRadii.X,
                new Vector2(inner.Left + inner.CornerRadii.X, inner.Top + inner.CornerRadii.X),
                inner.CornerRadii.X,
                -1f,
                -1f,
                tolerance) &&
            IsCornerSupportContained(
                new Vector2(outer.Right - outer.CornerRadii.Y, outer.Top + outer.CornerRadii.Y),
                outer.CornerRadii.Y,
                new Vector2(inner.Right - inner.CornerRadii.Y, inner.Top + inner.CornerRadii.Y),
                inner.CornerRadii.Y,
                1f,
                -1f,
                tolerance) &&
            IsCornerSupportContained(
                new Vector2(outer.Right - outer.CornerRadii.Z, outer.Bottom - outer.CornerRadii.Z),
                outer.CornerRadii.Z,
                new Vector2(inner.Right - inner.CornerRadii.Z, inner.Bottom - inner.CornerRadii.Z),
                inner.CornerRadii.Z,
                1f,
                1f,
                tolerance) &&
            IsCornerSupportContained(
                new Vector2(outer.Left + outer.CornerRadii.W, outer.Bottom - outer.CornerRadii.W),
                outer.CornerRadii.W,
                new Vector2(inner.Left + inner.CornerRadii.W, inner.Bottom - inner.CornerRadii.W),
                inner.CornerRadii.W,
                -1f,
                1f,
                tolerance);
    }

    private static bool IsCornerSupportContained(
        Vector2 outerCenter,
        float outerRadius,
        Vector2 innerCenter,
        float innerRadius,
        float normalXSign,
        float normalYSign,
        float tolerance)
    {
        if (outerRadius <= tolerance)
        {
            return true;
        }

        Vector2 centerDelta = innerCenter - outerCenter;
        float xSupport = normalXSign * centerDelta.X;
        float ySupport = normalYSign * centerDelta.Y;
        float maximumCenterSupport;
        if (xSupport > 0f && ySupport > 0f)
        {
            maximumCenterSupport = MathF.Sqrt(xSupport * xSupport + ySupport * ySupport);
        }
        else
        {
            maximumCenterSupport = MathF.Max(xSupport, ySupport);
        }

        return maximumCenterSupport + innerRadius <= outerRadius + tolerance;
    }

    private static bool TryReadDirectRoundedRectangleContour(
        PathFigure figure,
        out DirectRoundedRectangleContour contour)
    {
        contour = default;
        if (!figure.IsClosed || !figure.IsFilled || figure.Segments.Count is < 3 or > 12 ||
            !IsFinite(figure.StartPoint))
        {
            return false;
        }

        float left = figure.StartPoint.X;
        float top = figure.StartPoint.Y;
        float right = figure.StartPoint.X;
        float bottom = figure.StartPoint.Y;
        Vector2 current = figure.StartPoint;
        List<PathSegment> segments = figure.Segments;
        for (int segmentIndex = 0; segmentIndex < segments.Count; segmentIndex++)
        {
            if (!TryGetPathSegmentEndPoint(segments[segmentIndex], out Vector2 end) || !IsFinite(end))
            {
                return false;
            }

            left = MathF.Min(left, end.X);
            top = MathF.Min(top, end.Y);
            right = MathF.Max(right, end.X);
            bottom = MathF.Max(bottom, end.Y);
            current = end;
        }

        float width = right - left;
        float height = bottom - top;
        float tolerance = GetDirectRoundedTolerance(width, height);
        if (!float.IsFinite(width) || !float.IsFinite(height) ||
            width <= tolerance || height <= tolerance)
        {
            return false;
        }

        var radii = Vector4.Zero;
        uint cornerMask = 0;
        current = figure.StartPoint;
        for (int segmentIndex = 0; segmentIndex < segments.Count; segmentIndex++)
        {
            PathSegment segment = segments[segmentIndex];
            _ = TryGetPathSegmentEndPoint(segment, out Vector2 end);
            switch (segment)
            {
                case LineSegment:
                    if (!IsDirectRoundedBoundaryLine(current, end, left, top, right, bottom, tolerance))
                    {
                        return false;
                    }
                    break;
                case ArcSegment arc:
                    if (!TryClassifyDirectRoundedCornerArc(
                            current,
                            end,
                            arc,
                            left,
                            top,
                            right,
                            bottom,
                            tolerance,
                            out int cornerIndex,
                            out float radius) ||
                        (cornerMask & (1u << cornerIndex)) != 0)
                    {
                        return false;
                    }

                    cornerMask |= 1u << cornerIndex;
                    switch (cornerIndex)
                    {
                        case 0: radii.X = radius; break;
                        case 1: radii.Y = radius; break;
                        case 2: radii.Z = radius; break;
                        default: radii.W = radius; break;
                    }
                    break;
                default:
                    return false;
            }

            current = end;
        }

        if (!DirectRoundedPointsEqual(current, figure.StartPoint, tolerance) &&
            !IsDirectRoundedBoundaryLine(current, figure.StartPoint, left, top, right, bottom, tolerance))
        {
            return false;
        }

        if (radii.X + radii.Y > width + tolerance ||
            radii.W + radii.Z > width + tolerance ||
            radii.X + radii.W > height + tolerance ||
            radii.Y + radii.Z > height + tolerance ||
            !MatchesDirectRoundedCanonicalTopology(
                figure,
                left,
                top,
                right,
                bottom,
                radii,
                tolerance))
        {
            return false;
        }

        contour = new DirectRoundedRectangleContour(left, top, right, bottom, radii);
        return true;
    }

    private static bool MatchesDirectRoundedCanonicalTopology(
        PathFigure figure,
        float left,
        float top,
        float right,
        float bottom,
        Vector4 radii,
        float tolerance)
    {
        if (!DirectRoundedPointsEqual(
                figure.StartPoint,
                new Vector2(left + radii.X, top),
                tolerance))
        {
            return false;
        }

        List<PathSegment> segments = figure.Segments;
        int segmentIndex = 0;
        return MatchLine(new Vector2(right - radii.Y, top)) &&
            MatchOptionalArc(radii.Y, new Vector2(right, top + radii.Y)) &&
            MatchLine(new Vector2(right, bottom - radii.Z)) &&
            MatchOptionalArc(radii.Z, new Vector2(right - radii.Z, bottom)) &&
            MatchLine(new Vector2(left + radii.W, bottom)) &&
            MatchOptionalArc(radii.W, new Vector2(left, bottom - radii.W)) &&
            MatchLine(
                new Vector2(left, top + radii.X),
                allowImplicitClosingEdge: radii.X <= tolerance) &&
            MatchOptionalArc(radii.X, figure.StartPoint) &&
            segmentIndex == segments.Count;

        bool MatchLine(Vector2 expectedEnd, bool allowImplicitClosingEdge = false)
        {
            if (allowImplicitClosingEdge &&
                segmentIndex == segments.Count &&
                DirectRoundedPointsEqual(expectedEnd, figure.StartPoint, tolerance))
            {
                return true;
            }

            if (segmentIndex >= segments.Count ||
                segments[segmentIndex++] is not LineSegment line)
            {
                return false;
            }

            return DirectRoundedPointsEqual(line.Point, expectedEnd, tolerance);
        }

        bool MatchOptionalArc(float radius, Vector2 expectedEnd)
        {
            if (radius <= tolerance)
            {
                return true;
            }

            if (segmentIndex >= segments.Count ||
                segments[segmentIndex++] is not ArcSegment arc)
            {
                return false;
            }

            return DirectRoundedPointsEqual(arc.Point, expectedEnd, tolerance);
        }
    }

    private static bool TryClassifyDirectRoundedCornerArc(
        Vector2 start,
        Vector2 end,
        ArcSegment arc,
        float left,
        float top,
        float right,
        float bottom,
        float tolerance,
        out int cornerIndex,
        out float radius)
    {
        cornerIndex = -1;
        radius = arc.Size.X;
        if (!float.IsFinite(radius) || radius <= tolerance ||
            !float.IsFinite(arc.Size.Y) || MathF.Abs(arc.Size.Y - radius) > tolerance ||
            !float.IsFinite(arc.RotationAngle) || MathF.Abs(arc.RotationAngle) > tolerance ||
            arc.IsLargeArc || arc.SweepDirection != SweepDirection.Clockwise)
        {
            return false;
        }

        if (DirectRoundedPointsEqual(start, new Vector2(left, top + radius), tolerance) &&
            DirectRoundedPointsEqual(end, new Vector2(left + radius, top), tolerance))
        {
            cornerIndex = 0;
        }
        else if (DirectRoundedPointsEqual(start, new Vector2(right - radius, top), tolerance) &&
            DirectRoundedPointsEqual(end, new Vector2(right, top + radius), tolerance))
        {
            cornerIndex = 1;
        }
        else if (DirectRoundedPointsEqual(start, new Vector2(right, bottom - radius), tolerance) &&
            DirectRoundedPointsEqual(end, new Vector2(right - radius, bottom), tolerance))
        {
            cornerIndex = 2;
        }
        else if (DirectRoundedPointsEqual(start, new Vector2(left + radius, bottom), tolerance) &&
            DirectRoundedPointsEqual(end, new Vector2(left, bottom - radius), tolerance))
        {
            cornerIndex = 3;
        }

        return cornerIndex >= 0;
    }

    private static bool IsDirectRoundedBoundaryLine(
        Vector2 start,
        Vector2 end,
        float left,
        float top,
        float right,
        float bottom,
        float tolerance)
    {
        if (DirectRoundedPointsEqual(start, end, tolerance))
        {
            return true;
        }

        bool horizontal = MathF.Abs(start.Y - end.Y) <= tolerance &&
            (MathF.Abs(start.Y - top) <= tolerance || MathF.Abs(start.Y - bottom) <= tolerance) &&
            start.X >= left - tolerance && start.X <= right + tolerance &&
            end.X >= left - tolerance && end.X <= right + tolerance;
        bool vertical = MathF.Abs(start.X - end.X) <= tolerance &&
            (MathF.Abs(start.X - left) <= tolerance || MathF.Abs(start.X - right) <= tolerance) &&
            start.Y >= top - tolerance && start.Y <= bottom + tolerance &&
            end.Y >= top - tolerance && end.Y <= bottom + tolerance;
        return horizontal || vertical;
    }

    private static bool DirectRoundedPointsEqual(Vector2 left, Vector2 right, float tolerance) =>
        MathF.Abs(left.X - right.X) <= tolerance && MathF.Abs(left.Y - right.Y) <= tolerance;

    private static float GetDirectRoundedTolerance(float width, float height) =>
        MathF.Max(0.0001f, MathF.Max(MathF.Abs(width), MathF.Abs(height)) * 0.00001f);

    private static bool HasPartialRoundedCorners(DirectRoundedRectangleContour contour)
    {
        int roundedCornerCount = 0;
        if (contour.CornerRadii.X > 0f) roundedCornerCount++;
        if (contour.CornerRadii.Y > 0f) roundedCornerCount++;
        if (contour.CornerRadii.Z > 0f) roundedCornerCount++;
        if (contour.CornerRadii.W > 0f) roundedCornerCount++;
        return roundedCornerCount is > 0 and < 4;
    }

    private static bool HasAnyRoundedCorners(DirectRoundedRectangleContour contour) =>
        contour.CornerRadii.X > 0f ||
        contour.CornerRadii.Y > 0f ||
        contour.CornerRadii.Z > 0f ||
        contour.CornerRadii.W > 0f;

    private static bool HasUniformCorners(DirectRoundedRectangleContour contour) =>
        contour.CornerRadii.X > 0f &&
        MathF.Abs(contour.CornerRadii.Y - contour.CornerRadii.X) <= 0.0001f &&
        MathF.Abs(contour.CornerRadii.Z - contour.CornerRadii.X) <= 0.0001f &&
        MathF.Abs(contour.CornerRadii.W - contour.CornerRadii.X) <= 0.0001f;

    private PathGeometry? CullPathFiguresOutsideRasterViewport(
        PathGeometry path,
        Matrix4x4 transform)
    {
        if (path.IsCombined ||
            path.Figures.Count <= 1 ||
            ActiveCompilationContext != null ||
            _useGpuTransformsActive)
        {
            return path;
        }

        Rect viewport = _activeClipRect ?? new Rect(0f, 0f, _currentWidth, _currentHeight);
        float left = viewport.X - 1f;
        float top = viewport.Y - 1f;
        float right = viewport.X + viewport.Width + 1f;
        float bottom = viewport.Y + viewport.Height + 1f;
        if (right <= left || bottom <= top)
        {
            return null;
        }

        List<PathFigure>? visibleFigures = null;
        var figures = path.Figures;
        for (int figureIndex = 0; figureIndex < figures.Count; figureIndex++)
        {
            PathFigure figure = figures[figureIndex];
            bool isVisible = !PathGeometry.TryGetBounds(figure, out Vector2 localMin, out Vector2 localMax) ||
                TransformedBoundsIntersectViewport(
                    localMin,
                    localMax,
                    transform,
                    left,
                    top,
                    right,
                    bottom);
            if (isVisible)
            {
                visibleFigures?.Add(figure);
                continue;
            }

            if (visibleFigures == null)
            {
                visibleFigures = new List<PathFigure>(figures.Count);
                for (int visibleIndex = 0; visibleIndex < figureIndex; visibleIndex++)
                {
                    visibleFigures.Add(figures[visibleIndex]);
                }
            }
        }

        if (visibleFigures == null)
        {
            return path;
        }

        if (visibleFigures.Count == 0)
        {
            return null;
        }

        var visiblePath = new PathGeometry
        {
            FillRule = path.FillRule
        };
        visiblePath.Figures.AddRange(visibleFigures);
        return visiblePath;
    }

    private static bool TransformedBoundsIntersectViewport(
        Vector2 localMin,
        Vector2 localMax,
        Matrix4x4 transform,
        float left,
        float top,
        float right,
        float bottom)
    {
        Vector2 p0 = Vector2.Transform(localMin, transform);
        Vector2 p1 = Vector2.Transform(new Vector2(localMax.X, localMin.Y), transform);
        Vector2 p2 = Vector2.Transform(localMax, transform);
        Vector2 p3 = Vector2.Transform(new Vector2(localMin.X, localMax.Y), transform);
        float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
        float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
        float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
        float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
        return !float.IsFinite(minX) ||
            !float.IsFinite(minY) ||
            !float.IsFinite(maxX) ||
            !float.IsFinite(maxY) ||
            (maxX >= left && minX <= right && maxY >= top && minY <= bottom);
    }

    private void CompilePathCommand(
        RenderCommand cmd,
        Matrix4x4 transform,
        uint subpixelPhaseGrid = PathAtlas.DefaultSubpixelPhaseGrid,
        bool quantizeScale = false,
        float rasterScale = 0f,
        GlyphCoverageTransfer glyphCoverageTransfer = default)
    {
        SwitchBatch(BatchType.Vector);
        if (cmd.Path == null) return;

        if (_wavefrontFrameEnabled)
        {
            var activeTransform = cmd.Transform == default ? transform : cmd.Transform * transform;
            if (glyphCoverageTransfer != default || !CanCompileWavefrontPath(cmd, activeTransform))
            {
                throw WavefrontFrameFallbackException.Instance;
            }

            // The current compute grid stores at most 64 instances per cell.
            // A frame-wide instance bound guarantees no cell can silently drop
            // an otherwise eligible path; larger scenes use the Atlas retry.
            if (++_wavefrontFramePathCount > 64)
            {
                throw WavefrontFrameFallbackException.Instance;
            }

            (_wavefrontEngine ??= new WavefrontVectorEngine(_context)).DrawPath(
                cmd.Path,
                activeTransform,
                cmd.Brush!);
            return;
        }

        int startIndex = _vectorVerticesList.Count;

        transform = (cmd.Transform == default) ? transform : cmd.Transform * transform;
        var pathCoverageGamma = cmd.PathCoverageGamma < 0f ? 0f : cmd.PathCoverageGamma;
        if (cmd.UseVectorGlyphRendering && cmd.FontSize > 0f)
        {
            var staticZoom = ActiveCompilationContext?.StaticZoom ?? 1f;
            var (effectiveDpiScale, _, _) = ResolveTextRasterization(
                cmd.FontSize,
                transform,
                _currentDpiScale,
                staticZoom);
            var fontScaleX = cmd.HasFontTransform && float.IsFinite(cmd.FontTransform.X)
                ? cmd.FontTransform.X
                : 1f;
            var fontSkewX = cmd.HasFontTransform && float.IsFinite(cmd.FontTransform.Y)
                ? cmd.FontTransform.Y
                : 0f;
            pathCoverageGamma = MathF.Abs(fontSkewX) > 0.0001f || fontScaleX < 0f
                ? TransformedTextPathCoverageGamma
                : GetActiveTextPathCoverageGamma(
                    cmd.FontSize,
                    transform,
                    TransformMetrics.GetStrokeScale(transform),
                    effectiveDpiScale);
        }
        pathCoverageGamma = GlyphCoverageTransferPolicy.VectorEncoding(glyphCoverageTransfer, pathCoverageGamma);
        if (Options.EnableGpuHitTesting && !_suspendHitTestCacheWrites)
        {
            EnsurePathHitTestCompilation(cmd.Path);
        }

        bool compiledDirectRoundedFill = glyphCoverageTransfer == default && cmd.Brush != null &&
            TryCompileDirectRoundedRectanglePathFill(cmd, transform);
        if (cmd.Brush != null && !compiledDirectRoundedFill)
        {
            PathGeometry? rasterPath = CullPathFiguresOutsideRasterViewport(cmd.Path, transform);
            if (rasterPath == null)
            {
                goto CompilePathStroke;
            }

            float bIdx = RegisterBrush(cmd.Brush);
            var brush = cmd.Brush as SolidColorBrush;
            var color = brush?.Color ?? new Vector4(1f, 1f, 1f, 1f);

            // Coverage is rasterized at the final camera scale while the quad
            // remains in local coordinates for late GPU placement.
            var coverageTransform = _useGpuTransformsActive
                ? transform * _cameraViewMatrix
                : transform;
            var scaleX = new Vector2(coverageTransform.M11, coverageTransform.M12).Length();
            var scaleY = new Vector2(coverageTransform.M21, coverageTransform.M22).Length();
            if (scaleX < 0.0001f) scaleX = 1f;
            if (scaleY < 0.0001f) scaleY = 1f;
            if (!IsAxisAlignedClipTransform(coverageTransform))
            {
                scaleX = scaleY = Math.Max(scaleX, scaleY);
            }

            // Ordinary paths own coverage in physical target pixels. Glyph
            // callers can retain their explicit logical/device raster policy.
            rasterScale = float.IsFinite(rasterScale) && rasterScale > 0f
                ? rasterScale
                : _currentDpiScale;
            scaleX *= rasterScale;
            scaleY *= rasterScale;

            var info = _pathAtlas.GetOrCreatePath(
                rasterPath,
                scaleX,
                scaleY,
                GetSubpixelPhase(coverageTransform.M41 * rasterScale),
                GetSubpixelPhase(coverageTransform.M42 * rasterScale),
                cmd.IsEdgeAliased ? 1u : cmd.PathSampleGrid,
                subpixelPhaseGrid,
                quantizeScale);
            if (info.Width > 0 && info.Height > 0)
            {
                float unscaledMinX = info.MinX / info.Key.ScaleX;
                float unscaledMinY = info.MinY / info.Key.ScaleY;
                float unscaledWidth = info.Width / info.Key.ScaleX;
                float unscaledHeight = info.Height / info.Key.ScaleY;

                var v0 = Vector2.Transform(new Vector2(unscaledMinX, unscaledMinY), transform);
                var v1 = Vector2.Transform(new Vector2(unscaledMinX + unscaledWidth, unscaledMinY), transform);
                var v2 = Vector2.Transform(new Vector2(unscaledMinX + unscaledWidth, unscaledMinY + unscaledHeight), transform);
                var v3 = Vector2.Transform(new Vector2(unscaledMinX, unscaledMinY + unscaledHeight), transform);

                var uv0 = new Vector2(info.X + info.Key.SubpixelX, info.Y + info.Key.SubpixelY);
                var uv1 = new Vector2(info.X + info.Width + info.Key.SubpixelX, info.Y + info.Key.SubpixelY);
                var uv2 = new Vector2(info.X + info.Width + info.Key.SubpixelX, info.Y + info.Height + info.Key.SubpixelY);
                var uv3 = new Vector2(info.X + info.Key.SubpixelX, info.Y + info.Height + info.Key.SubpixelY);

                var cp0 = new Vector2(unscaledMinX, unscaledMinY);
                var cp1 = new Vector2(unscaledMinX + unscaledWidth, unscaledMinY);
                var cp2 = new Vector2(unscaledMinX + unscaledWidth, unscaledMinY + unscaledHeight);
                var cp3 = new Vector2(unscaledMinX, unscaledMinY + unscaledHeight);

                if (_activeClipRect.HasValue && !_useGpuTransformsActive)
                {
                    float rx1 = MathF.Min(MathF.Min(v0.X, v1.X), MathF.Min(v2.X, v3.X));
                    float rx2 = MathF.Max(MathF.Max(v0.X, v1.X), MathF.Max(v2.X, v3.X));
                    float ry1 = MathF.Min(MathF.Min(v0.Y, v1.Y), MathF.Min(v2.Y, v3.Y));
                    float ry2 = MathF.Max(MathF.Max(v0.Y, v1.Y), MathF.Max(v2.Y, v3.Y));

                    float clipLeft = _activeClipRect.Value.X;
                    float clipTop = _activeClipRect.Value.Y;
                    float clipRight = clipLeft + _activeClipRect.Value.Width;
                    float clipBottom = clipTop + _activeClipRect.Value.Height;

                    if (rx2 <= clipLeft || rx1 >= clipRight || ry2 <= clipTop || ry1 >= clipBottom)
                    {
                        return; // Completely clipped!
                    }
                }

                uint idxStart = (uint)_vectorVerticesList.Count;

                int originalVertexCount = _vectorVerticesList.Count;
                CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + 4);
                var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, 4);
                var pathShapeType = EncodeShapeType(cmd, 4f);
                // Only a unit physical canvas with no late transform can use
                // these world points as device pixels. Fractional cached-source
                // extents, explicit viewports and scaled/DPI targets keep filtering.
                bool exactPixelMapping = !_useGpuTransformsActive
                    && _currentDpiScale == 1f
                    && CurrentCanvasPixelX == 0f && CurrentCanvasPixelY == 0f
                    && CurrentCanvasPixelWidth == _currentWidth
                    && CurrentCanvasPixelHeight == _currentHeight
                    && _currentProjection.M11 == 2f / _currentWidth
                    && _currentProjection.M22 == -2f / _currentHeight
                    && PathAtlasPixelMapping.IsExact(
                        [v0, v1, v2, v3], [uv0, uv1, uv2, uv3]);
                // Shape 4 has no stroke. -1 transports the proven pixel-copy
                // policy; the vertex shader disables it for any late transform.
                float pathPixelPolicy = exactPixelMapping ? -1f : 0f;

                vertexSpan[0] = new VectorVertex(v0, color, uv0, bIdx, shapeSize: cp0, cornerRadius: pathCoverageGamma, strokeThickness: pathPixelPolicy, shapeType: pathShapeType);
                vertexSpan[1] = new VectorVertex(v1, color, uv1, bIdx, shapeSize: cp1, cornerRadius: pathCoverageGamma, strokeThickness: pathPixelPolicy, shapeType: pathShapeType);
                vertexSpan[2] = new VectorVertex(v2, color, uv2, bIdx, shapeSize: cp2, cornerRadius: pathCoverageGamma, strokeThickness: pathPixelPolicy, shapeType: pathShapeType);
                vertexSpan[3] = new VectorVertex(v3, color, uv3, bIdx, shapeSize: cp3, cornerRadius: pathCoverageGamma, strokeThickness: pathPixelPolicy, shapeType: pathShapeType);

                int originalIndexCount = _vectorIndicesList.Count;
                CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + 6);
                var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, 6);

                indexSpan[0] = idxStart;
                indexSpan[1] = idxStart + 1;
                indexSpan[2] = idxStart + 2;
                indexSpan[3] = idxStart;
                indexSpan[4] = idxStart + 2;
                indexSpan[5] = idxStart + 3;
            }
        }

CompilePathStroke:

        if (IsRenderableStroke(cmd.Pen))
        {
            // A canonical sharp-rectangle fill may have been emitted through
            // the specialized SolidRect pipeline. Path strokes use the vector
            // vertex contract, so restore that batch before appending their
            // geometry instead of associating it with the fill pipeline.
            if (compiledDirectRoundedFill)
            {
                SwitchBatch(BatchType.Vector);
            }

            var stroke = ResolveStrokeCompileState(cmd, transform);
            if (!stroke.IsValid)
            {
                return;
            }

            if (cmd.Pen!.HasDashPattern)
            {
                if (TryPrepareLinearDashCommand(cmd, cmd.Path, stroke.LocalThickness, out var preparedCommand))
                {
                    if (_activeClipRect.HasValue)
                    {
                        var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
                        for (int i = startIndex; i < vertices.Length; i++)
                        {
                            var vertex = vertices[i];
                            vertex.Position = ClampToClip(vertex.Position);
                            vertices[i] = vertex;
                        }
                    }
                    CompilePathCommand(preparedCommand, transform, subpixelPhaseGrid, quantizeScale, rasterScale);
                    return;
                }
                PathGeometry dashedPath;
                Pen undashedPen;
                if (cmd.GeometryCache?.TryGetDashedStrokePath(
                        cmd.Pen,
                        stroke.LocalThickness,
                        out dashedPath,
                        out undashedPen) != true)
                {
                    if (!TryCreateDashedStrokePath(
                            cmd.Path,
                            cmd.Pen,
                            stroke.LocalThickness,
                            out dashedPath))
                    {
                        throw new NotSupportedException("Dashed strokes are not supported for this path geometry.");
                    }

                    undashedPen = CreateUndashedPen(cmd.Pen, stroke.LocalThickness);
                }

                var dashedCmd = cmd;
                dashedCmd.Brush = null;
                dashedCmd.Path = dashedPath;
                dashedCmd.Pen = undashedPen;
                dashedCmd.Transform = default;
                dashedCmd.IsPenThicknessLocal = true;
                if (_activeClipRect.HasValue)
                {
                    var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
                    for (int i = startIndex; i < vertices.Length; i++)
                    {
                        var v = vertices[i];
                        v.Position = ClampToClip(v.Position);
                        vertices[i] = v;
                    }
                }

                CompilePathCommand(
                    dashedCmd,
                    transform,
                    subpixelPhaseGrid,
                    quantizeScale,
                    rasterScale);
                return;
            }

            float penBrushIdx = RegisterBrush(cmd.Pen.Brush);
            var penSolidColor = (cmd.Pen.Brush is SolidColorBrush solid) ? solid.Color : new Vector4(1f, 1f, 1f, 1f);
            float thickness = stroke.EncodedThickness;
            var useAffineStrokeGeometry = stroke.RequiresAffineGeometry;
            var localAffineThickness = stroke.LocalGeometryThickness;

            int maxVertices = 0;
            int maxIndices = 0;
            var pathFigures = cmd.Path.Figures;
            for (int figureIndex = 0; figureIndex < pathFigures.Count; figureIndex++)
            {
                var figure = pathFigures[figureIndex];
                var startLineCap = figure.StrokeStartLineCap ?? cmd.Pen.StartLineCap;
                var endLineCap = figure.StrokeEndLineCap ?? cmd.Pen.EndLineCap;
                int maxJoinTriangles = CountStrokeSegmentJoinTriangleBudget(figure);
                maxVertices += maxJoinTriangles * 4;
                maxIndices += maxJoinTriangles * 6;

                int maxCapTriangles = CountStrokeSegmentCapTriangleBudget(figure, startLineCap, endLineCap);
                maxVertices += maxCapTriangles * 4;
                maxIndices += maxCapTriangles * 6;

                var currentPoint = figure.StartPoint;
                var figureSegments = figure.Segments;
                for (int segmentIndex = 0; segmentIndex < figureSegments.Count; segmentIndex++)
                {
                    var segment = figureSegments[segmentIndex];
                    var segmentStart = currentPoint;
                    if (!segment.IsStroked)
                    {
                        if (TryGetPathSegmentEndPoint(segment, out var skippedSegmentEndPoint))
                        {
                            currentPoint = skippedSegmentEndPoint;
                        }

                        continue;
                    }

                    if (segment is RationalQuadraticBezierSegment or
                        RationalCubicBezierSegment)
                    {
                        throw new NotSupportedException(
                            "Rational path segments currently support fill and clip rendering only.");
                    }

                    if (segment is LineSegment)
                    {
                        maxVertices += 4;
                        maxIndices += 6;
                    }
                    else if (segment is QuadraticBezierSegment)
                    {
                        int N = useAffineStrokeGeometry
                            ? GetAffineQuadraticSegmentCount(
                                segmentStart,
                                ((QuadraticBezierSegment)segment).ControlPoint,
                                ((QuadraticBezierSegment)segment).Point,
                                transform)
                            : 24;
                        maxVertices += useAffineStrokeGeometry ? 4 * N : 2 * (N + 1);
                        maxIndices += 6 * N;
                    }
                    else if (segment is CubicBezierSegment)
                    {
                        var cubic = (CubicBezierSegment)segment;
                        int N = useAffineStrokeGeometry
                            ? GetAffineCubicSegmentCount(
                                segmentStart,
                                cubic.ControlPoint1,
                                cubic.ControlPoint2,
                                cubic.Point,
                                transform)
                            : 24;
                        maxVertices += useAffineStrokeGeometry ? 4 * N : 2 * (N + 1);
                        maxIndices += 6 * N;
                    }
                    else if (segment is ArcSegment arc)
                    {
                        if (!useAffineStrokeGeometry && CanUseArcSdfStroke(segmentStart, arc, transform))
                        {
                            maxVertices += 4;
                            maxIndices += 6;
                        }
                        else
                        {
                            var maxAngle = useAffineStrokeGeometry
                                ? AffineStrokeArcMaxAngleRadians
                                : ArcSegmentGeometry.DefaultFlattenAngleRadians;
                            var segmentCount = ArcSegmentGeometry.CountFlattenedSegments(segmentStart, arc, maxAngle);
                            maxVertices += 4 * segmentCount;
                            maxIndices += 6 * segmentCount;
                        }
                    }

                    if (TryGetPathSegmentEndPoint(segment, out var segmentEndPoint))
                    {
                        currentPoint = segmentEndPoint;
                    }
                }
                if (figure.IsClosed)
                {
                    maxVertices += 4;
                    maxIndices += 6;
                }
            }

            int vertexStart = _vectorVerticesList.Count;
            int indexStart = _vectorIndicesList.Count;

            CollectionsMarshal.SetCount(_vectorVerticesList, vertexStart + maxVertices);
            CollectionsMarshal.SetCount(_vectorIndicesList, indexStart + maxIndices);

            var verticesSpan = CollectionsMarshal.AsSpan(_vectorVerticesList);
            var indicesSpan = CollectionsMarshal.AsSpan(_vectorIndicesList);

            int currentVertexCount = vertexStart;
            int currentIndexCount = indexStart;

            for (int figureIndex = 0; figureIndex < pathFigures.Count; figureIndex++)
            {
                var figure = pathFigures[figureIndex];
                var startLineCap = figure.StrokeStartLineCap ?? cmd.Pen.StartLineCap;
                var endLineCap = figure.StrokeEndLineCap ?? cmd.Pen.EndLineCap;
                var currentPoint = figure.StartPoint;
                var firstSegmentStartDirection = default(Vector2);
                var previousSegmentEndDirection = default(Vector2);
                var firstSegmentSmoothJoin = false;
                var hasFirstSegmentStartDirection = false;
                var hasPreviousSegmentEndDirection = false;
                var hasLastCapCandidate = false;
                var hasDegenerateStrokeCandidate = false;
                var degenerateStrokeCenter = default(Vector2);
                var lastCapCenter = default(Vector2);
                var lastCapDirection = default(Vector2);
                var isFirstSegment = true;

                var figureSegments = figure.Segments;
                for (int segmentIndex = 0; segmentIndex < figureSegments.Count; segmentIndex++)
                {
                    var segment = figureSegments[segmentIndex];
                    var segmentStart = currentPoint;
                    if (!segment.IsStroked)
                    {
                        if (!figure.IsClosed && hasLastCapCandidate)
                        {
                            AppendPathStrokeSegmentCapTriangles(
                                verticesSpan,
                                indicesSpan,
                                ref currentVertexCount,
                                ref currentIndexCount,
                                penSolidColor,
                                penBrushIdx,
                                localAffineThickness,
                                lastCapCenter,
                                lastCapDirection,
                                transform,
                                useAffineStrokeGeometry,
                                stroke.IsHairline,
                                stroke.IsFixedDevice,
                                stroke.DeviceThickness,
                                cmd.IsEdgeAliased,
                                isStart: false,
                                lineCap: endLineCap);
                        }
                        else if (!figure.IsClosed && hasDegenerateStrokeCandidate)
                        {
                            AppendDegenerateStrokeCapVertices(
                                verticesSpan,
                                indicesSpan,
                                ref currentVertexCount,
                                ref currentIndexCount,
                                cmd.Pen,
                                penSolidColor,
                                penBrushIdx,
                                stroke.DeviceThickness,
                                degenerateStrokeCenter,
                                transform,
                                cmd.IsEdgeAliased);
                        }

                        if (TryGetPathSegmentEndPoint(segment, out var skippedSegmentEndPoint))
                        {
                            currentPoint = skippedSegmentEndPoint;
                        }

                        firstSegmentStartDirection = default;
                        previousSegmentEndDirection = default;
                        firstSegmentSmoothJoin = false;
                        hasFirstSegmentStartDirection = false;
                        hasPreviousSegmentEndDirection = false;
                        hasLastCapCandidate = false;
                        hasDegenerateStrokeCandidate = false;
                        degenerateStrokeCenter = default;
                        lastCapCenter = default;
                        lastCapDirection = default;
                        isFirstSegment = true;
                        continue;
                    }

                    var hasSegmentStartDirection = TryGetPathSegmentStartDirection(segment, segmentStart, out var segmentStartDirection);
                    var hasSegmentEndDirection = TryGetPathSegmentEndDirection(segment, segmentStart, out var segmentEndDirection);
                    if (!hasSegmentStartDirection &&
                        !hasSegmentEndDirection &&
                        TryGetPathSegmentEndPoint(segment, out var degenerateEndPoint) &&
                        Vector2.DistanceSquared(segmentStart, degenerateEndPoint) <= StrokeEpsilon * StrokeEpsilon)
                    {
                        if (isFirstSegment)
                        {
                            hasDegenerateStrokeCandidate = true;
                            degenerateStrokeCenter = segmentStart;
                        }

                        currentPoint = degenerateEndPoint;
                        continue;
                    }

                    hasDegenerateStrokeCandidate = false;
                    if (isFirstSegment && hasSegmentStartDirection)
                    {
                        firstSegmentStartDirection = segmentStartDirection;
                        firstSegmentSmoothJoin = segment.IsSmoothJoin;
                        hasFirstSegmentStartDirection = true;
                    }

                    if (!figure.IsClosed &&
                        isFirstSegment &&
                        hasSegmentStartDirection)
                    {
                        AppendPathStrokeSegmentCapTriangles(
                            verticesSpan,
                            indicesSpan,
                            ref currentVertexCount,
                            ref currentIndexCount,
                            penSolidColor,
                            penBrushIdx,
                            localAffineThickness,
                            segmentStart,
                            segmentStartDirection,
                            transform,
                            useAffineStrokeGeometry,
                            stroke.IsHairline,
                            stroke.IsFixedDevice,
                            stroke.DeviceThickness,
                            cmd.IsEdgeAliased,
                            isStart: true,
                            lineCap: startLineCap);
                    }

                    if (!isFirstSegment &&
                        hasPreviousSegmentEndDirection &&
                        hasSegmentStartDirection)
                    {
                        AppendPathStrokeSegmentJoinTriangles(
                            verticesSpan,
                            indicesSpan,
                            ref currentVertexCount,
                            ref currentIndexCount,
                            cmd.Pen,
                            penSolidColor,
                            penBrushIdx,
                            localAffineThickness,
                            segmentStart,
                            previousSegmentEndDirection,
                            segmentStartDirection,
                            transform,
                            useAffineStrokeGeometry,
                            cmd.IsEdgeAliased,
                            segment.IsSmoothJoin);
                    }

                    if (segment is LineSegment line)
                    {
                        var lineStart = segmentStart;
                        var lineEnd = line.Point;

                        if (useAffineStrokeGeometry)
                        {
                            AppendAffineStrokeLineVertices(
                                verticesSpan,
                                indicesSpan,
                                ref currentVertexCount,
                                ref currentIndexCount,
                                penSolidColor,
                                penBrushIdx,
                                localAffineThickness,
                                lineStart,
                                lineEnd,
                                transform,
                                cmd.IsEdgeAliased);
                        }
                        else
                        {
                            AppendStrokeLineVertices(
                                verticesSpan,
                                indicesSpan,
                                ref currentVertexCount,
                                ref currentIndexCount,
                                penSolidColor,
                                penBrushIdx,
                                thickness,
                                Vector2.Transform(lineStart, transform),
                                Vector2.Transform(lineEnd, transform),
                                cmd.IsEdgeAliased);
                        }

                        currentPoint = lineEnd;
                        hasLastCapCandidate = hasSegmentEndDirection;
                        lastCapDirection = segmentEndDirection;
                        hasPreviousSegmentEndDirection = hasLastCapCandidate;
                        previousSegmentEndDirection = lastCapDirection;
                        lastCapCenter = lineEnd;
                        isFirstSegment = false;
                    }
                    else if (segment is QuadraticBezierSegment quad)
                    {
                        if (useAffineStrokeGeometry)
                        {
                            AppendAffineStrokeQuadraticVertices(
                                verticesSpan,
                                indicesSpan,
                                ref currentVertexCount,
                                ref currentIndexCount,
                                penBrushIdx,
                                localAffineThickness,
                                segmentStart,
                                quad.ControlPoint,
                                quad.Point,
                                transform,
                                cmd.IsEdgeAliased,
                                GetAffineQuadraticSegmentCount(
                                    segmentStart,
                                    quad.ControlPoint,
                                    quad.Point,
                                    transform));
                        }
                        else
                        {
                            var p0_trans = Vector2.Transform(segmentStart, transform);
                            var p1_trans = Vector2.Transform(quad.ControlPoint, transform);
                            var p2_trans = Vector2.Transform(quad.Point, transform);

                            const int N = 24;
                            uint idxStart = (uint)currentVertexCount;

                            var baseVertex = new VectorVertex(p0_trans, Vector4.Zero, p1_trans, penBrushIdx, p2_trans, idxStart, thickness, EncodeShapeType(cmd, 5f));
                            int vertexToAdd = 2 * (N + 1);
                            verticesSpan.Slice(currentVertexCount, vertexToAdd).Fill(baseVertex);
                            currentVertexCount += vertexToAdd;

                            for (int i = 0; i < N; i++)
                            {
                                uint currentLeft = (uint)(idxStart + 2 * i);
                                uint currentRight = (uint)(idxStart + 2 * i + 1);
                                uint nextLeft = (uint)(idxStart + 2 * i + 2);
                                uint nextRight = (uint)(idxStart + 2 * i + 3);

                                indicesSpan[currentIndexCount++] = currentLeft;
                                indicesSpan[currentIndexCount++] = currentRight;
                                indicesSpan[currentIndexCount++] = nextLeft;

                                indicesSpan[currentIndexCount++] = currentRight;
                                indicesSpan[currentIndexCount++] = nextRight;
                                indicesSpan[currentIndexCount++] = nextLeft;
                            }
                        }

                        currentPoint = quad.Point;
                        hasLastCapCandidate = hasSegmentEndDirection;
                        lastCapDirection = segmentEndDirection;
                        hasPreviousSegmentEndDirection = hasLastCapCandidate;
                        previousSegmentEndDirection = lastCapDirection;
                        lastCapCenter = quad.Point;
                        isFirstSegment = false;
                    }
                    else if (segment is CubicBezierSegment cubic)
                    {
                        if (useAffineStrokeGeometry)
                        {
                            AppendAffineStrokeCubicVertices(
                                verticesSpan,
                                indicesSpan,
                                ref currentVertexCount,
                                ref currentIndexCount,
                                penBrushIdx,
                                localAffineThickness,
                                segmentStart,
                                cubic.ControlPoint1,
                                cubic.ControlPoint2,
                                cubic.Point,
                                transform,
                                cmd.IsEdgeAliased,
                                GetAffineCubicSegmentCount(
                                    segmentStart,
                                    cubic.ControlPoint1,
                                    cubic.ControlPoint2,
                                    cubic.Point,
                                    transform));
                        }
                        else
                        {
                            var p0_trans = Vector2.Transform(segmentStart, transform);
                            var p1_trans = Vector2.Transform(cubic.ControlPoint1, transform);
                            var p2_trans = Vector2.Transform(cubic.ControlPoint2, transform);
                            var p3_trans = Vector2.Transform(cubic.Point, transform);

                            const int N = 24;
                            uint idxStart = (uint)currentVertexCount;

                            var baseVertex = new VectorVertex(p0_trans, new Vector4(p3_trans.X, p3_trans.Y, 0f, 0f), p1_trans, penBrushIdx, p2_trans, idxStart, thickness, EncodeShapeType(cmd, 6f));
                            int vertexToAdd = 2 * (N + 1);
                            verticesSpan.Slice(currentVertexCount, vertexToAdd).Fill(baseVertex);
                            currentVertexCount += vertexToAdd;

                            for (int i = 0; i < N; i++)
                            {
                                uint currentLeft = (uint)(idxStart + 2 * i);
                                uint currentRight = (uint)(idxStart + 2 * i + 1);
                                uint nextLeft = (uint)(idxStart + 2 * i + 2);
                                uint nextRight = (uint)(idxStart + 2 * i + 3);

                                indicesSpan[currentIndexCount++] = currentLeft;
                                indicesSpan[currentIndexCount++] = currentRight;
                                indicesSpan[currentIndexCount++] = nextLeft;

                                indicesSpan[currentIndexCount++] = currentRight;
                                indicesSpan[currentIndexCount++] = nextRight;
                                indicesSpan[currentIndexCount++] = nextLeft;
                            }
                        }

                        currentPoint = cubic.Point;
                        hasLastCapCandidate = hasSegmentEndDirection;
                        lastCapDirection = segmentEndDirection;
                        hasPreviousSegmentEndDirection = hasLastCapCandidate;
                        previousSegmentEndDirection = lastCapDirection;
                        lastCapCenter = cubic.Point;
                        isFirstSegment = false;
                    }
                    else if (segment is ArcSegment arc)
                    {
                        var appendedArc = useAffineStrokeGeometry
                            ? AppendAffineStrokeArcVertices(
                                verticesSpan,
                                indicesSpan,
                                ref currentVertexCount,
                                ref currentIndexCount,
                                penBrushIdx,
                                localAffineThickness,
                                segmentStart,
                                arc,
                                transform,
                                cmd.IsEdgeAliased)
                            : AppendStrokeArcVertices(
                                verticesSpan,
                                indicesSpan,
                                ref currentVertexCount,
                                ref currentIndexCount,
                                penBrushIdx,
                                thickness,
                                segmentStart,
                                arc,
                                transform,
                                cmd.IsEdgeAliased);
                        if (!appendedArc)
                        {
                            var points = ArcSegmentGeometry.FlattenArc(segmentStart, arc);
                            for (int i = 0; i < points.Length - 1; i++)
                            {
                                var arcLineStart = points[i];
                                var arcLineEnd = points[i + 1];
                                if (arcLineStart == arcLineEnd)
                                {
                                    continue;
                                }

                                if (useAffineStrokeGeometry)
                                {
                                    AppendAffineStrokeLineVertices(
                                        verticesSpan,
                                        indicesSpan,
                                        ref currentVertexCount,
                                        ref currentIndexCount,
                                        penSolidColor,
                                        penBrushIdx,
                                        localAffineThickness,
                                        arcLineStart,
                                        arcLineEnd,
                                        transform,
                                        cmd.IsEdgeAliased);
                                }
                                else
                                {
                                    AppendStrokeLineVertices(
                                        verticesSpan,
                                        indicesSpan,
                                        ref currentVertexCount,
                                        ref currentIndexCount,
                                        penSolidColor,
                                        penBrushIdx,
                                        thickness,
                                        Vector2.Transform(arcLineStart, transform),
                                        Vector2.Transform(arcLineEnd, transform),
                                        cmd.IsEdgeAliased);
                                }
                            }
                        }

                        currentPoint = arc.Point;
                        hasLastCapCandidate = hasSegmentEndDirection;
                        lastCapDirection = segmentEndDirection;
                        hasPreviousSegmentEndDirection = hasLastCapCandidate;
                        previousSegmentEndDirection = lastCapDirection;
                        lastCapCenter = arc.Point;
                        isFirstSegment = false;
                    }
                    else if (TryGetPathSegmentEndPoint(segment, out var segmentEndPoint))
                    {
                        currentPoint = segmentEndPoint;
                        hasPreviousSegmentEndDirection = false;
                        hasLastCapCandidate = false;
                        isFirstSegment = false;
                    }
                }

                if (!figure.IsClosed && hasLastCapCandidate)
                {
                    AppendPathStrokeSegmentCapTriangles(
                        verticesSpan,
                        indicesSpan,
                        ref currentVertexCount,
                        ref currentIndexCount,
                        penSolidColor,
                        penBrushIdx,
                        localAffineThickness,
                        lastCapCenter,
                        lastCapDirection,
                        transform,
                        useAffineStrokeGeometry,
                        stroke.IsHairline,
                        stroke.IsFixedDevice,
                        stroke.DeviceThickness,
                        cmd.IsEdgeAliased,
                        isStart: false,
                        lineCap: endLineCap);
                }
                else if (!figure.IsClosed && hasDegenerateStrokeCandidate)
                {
                    AppendDegenerateStrokeCapVertices(
                        verticesSpan,
                        indicesSpan,
                        ref currentVertexCount,
                        ref currentIndexCount,
                        cmd.Pen,
                        penSolidColor,
                        penBrushIdx,
                        stroke.DeviceThickness,
                        degenerateStrokeCenter,
                        transform,
                        cmd.IsEdgeAliased);
                }
                else if (figure.IsClosed && currentPoint != figure.StartPoint)
                {
                    var closeLineStart = currentPoint;
                    var closeLineEnd = figure.StartPoint;
                    var closeLineDirection = closeLineEnd - closeLineStart;

                    if (hasPreviousSegmentEndDirection)
                    {
                        AppendPathStrokeSegmentJoinTriangles(
                            verticesSpan,
                            indicesSpan,
                            ref currentVertexCount,
                            ref currentIndexCount,
                            cmd.Pen,
                            penSolidColor,
                            penBrushIdx,
                            localAffineThickness,
                            closeLineStart,
                            previousSegmentEndDirection,
                            closeLineDirection,
                            transform,
                            useAffineStrokeGeometry,
                            cmd.IsEdgeAliased,
                            isSmoothJoin: false);
                    }

                    if (useAffineStrokeGeometry)
                    {
                        AppendAffineStrokeLineVertices(
                            verticesSpan,
                            indicesSpan,
                            ref currentVertexCount,
                            ref currentIndexCount,
                            penSolidColor,
                            penBrushIdx,
                            localAffineThickness,
                            closeLineStart,
                            closeLineEnd,
                            transform,
                            cmd.IsEdgeAliased);
                    }
                    else
                    {
                        AppendStrokeLineVertices(
                            verticesSpan,
                            indicesSpan,
                            ref currentVertexCount,
                            ref currentIndexCount,
                            penSolidColor,
                            penBrushIdx,
                            thickness,
                            Vector2.Transform(closeLineStart, transform),
                            Vector2.Transform(closeLineEnd, transform),
                            cmd.IsEdgeAliased);
                    }

                    if (hasFirstSegmentStartDirection)
                    {
                        AppendPathStrokeSegmentJoinTriangles(
                            verticesSpan,
                            indicesSpan,
                            ref currentVertexCount,
                            ref currentIndexCount,
                            cmd.Pen,
                            penSolidColor,
                            penBrushIdx,
                            localAffineThickness,
                            closeLineEnd,
                            closeLineDirection,
                            firstSegmentStartDirection,
                            transform,
                            useAffineStrokeGeometry,
                            cmd.IsEdgeAliased,
                            firstSegmentSmoothJoin);
                    }
                }
                else if (figure.IsClosed &&
                         hasPreviousSegmentEndDirection &&
                         hasFirstSegmentStartDirection &&
                         currentPoint == figure.StartPoint)
                {
                    AppendPathStrokeSegmentJoinTriangles(
                        verticesSpan,
                        indicesSpan,
                        ref currentVertexCount,
                        ref currentIndexCount,
                        cmd.Pen,
                        penSolidColor,
                        penBrushIdx,
                        localAffineThickness,
                        figure.StartPoint,
                        previousSegmentEndDirection,
                        firstSegmentStartDirection,
                        transform,
                        useAffineStrokeGeometry,
                        cmd.IsEdgeAliased,
                        firstSegmentSmoothJoin);
                }
            }

            CollectionsMarshal.SetCount(_vectorVerticesList, currentVertexCount);
            CollectionsMarshal.SetCount(_vectorIndicesList, currentIndexCount);

            if (_activeClipRect.HasValue)
            {
                var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
                for (int i = vertexStart; i < vertices.Length; i++)
                {
                    var v = vertices[i];
                    v.Position = ClampToClip(v.Position);
                    vertices[i] = v;
                }
            }
        }
    }

    private bool CanCompileWavefrontPath(
        in RenderCommand cmd,
        in Matrix4x4 activeTransform)
    {
        if (cmd.Path == null ||
            cmd.Path.IsCombined ||
            cmd.Path.FillRule != FillRule.Nonzero ||
            cmd.Brush is not SolidColorBrush solid ||
            IsRenderableStroke(cmd.Pen) ||
            cmd.UseVectorGlyphRendering ||
            cmd.IsEdgeAliased ||
            solid.Opacity != 1f ||
            solid.Color.W != 1f ||
            !IsFiniteVector4(solid.Color) ||
            _activeOpacity != 1f ||
            _activeClipRect.HasValue ||
            _maskStack.Count != 0 ||
            _activeBlendMode != GpuBlendMode.SrcOver ||
            _offscreenRenderDepth != 0 ||
            _suspendHitTestCacheWrites ||
            _useGpuTransformsActive ||
            !IsFiniteInvertibleAffine2D(activeTransform) ||
            RequiresAffineStrokeGeometry(activeTransform))
        {
            return false;
        }

        var hasSegment = false;
        var figures = cmd.Path.Figures;
        for (var figureIndex = 0; figureIndex < figures.Count; figureIndex++)
        {
            var figure = figures[figureIndex];
            if (!figure.IsFilled || !figure.IsClosed)
            {
                return false;
            }

            var segments = figure.Segments;
            for (var segmentIndex = 0; segmentIndex < segments.Count; segmentIndex++)
            {
                if (segments[segmentIndex] is not LineSegment and
                    not QuadraticBezierSegment and
                    not CubicBezierSegment)
                {
                    return false;
                }

                hasSegment = true;
            }
        }

        return hasSegment;
    }

    private static bool IsFiniteVector4(in Vector4 value) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) &&
        float.IsFinite(value.W);

    internal static bool TryCreateDashedStrokePath(PathGeometry source, Pen pen, out PathGeometry dashedPath)
    {
        return TryCreateDashedStrokePath(
            source,
            pen,
            pen.IsHairline ? 1f : pen.Thickness,
            out dashedPath);
    }

    internal static bool TryCreateDashedStrokePath(
        PathGeometry source,
        Pen pen,
        float localThickness,
        out PathGeometry dashedPath,
        bool rejectUnrepresentedTerminalCaps = false)
    {
        bool result = TryCreateDashedStrokePath(source, pen, localThickness, out dashedPath,
            out var terminalCaps, captureTerminalCaps: rejectUnrepresentedTerminalCaps);
        return result && terminalCaps == null;
    }

    internal static bool TryCreateDashedStrokePath(
        PathGeometry source,
        Pen pen,
        float localThickness,
        out PathGeometry dashedPath,
        out List<DirectedStrokeCaps>? terminalCaps,
        bool captureTerminalCaps)
    {
        terminalCaps = null;
        dashedPath = new PathGeometry
        {
            FillRule = source.FillRule
        };

        if (source.IsCombined)
        {
            return false;
        }

        var dashArray = pen.DashArrayStorage;
        var dashThickness = pen.IsHairline ? 1f : localThickness;
        if (dashArray is not { Length: > 0 } ||
            !DashPattern.TryCreate(dashArray, pen.DashOffset, dashThickness, out var pattern))
        {
            return false;
        }

        var sourceFigures = source.Figures;
        for (int figureIndex = 0; figureIndex < sourceFigures.Count; figureIndex++)
        {
            var figure = sourceFigures[figureIndex];
            if (figure == null || !float.IsFinite(figure.StartPoint.X) || !float.IsFinite(figure.StartPoint.Y))
                return false;
            var dashedFigureStartIndex = dashedPath.Figures.Count;
            var patternIndex = pattern.InitialIndex;
            var distanceInPattern = pattern.InitialDistance;
            bool sourceStartEligible = (patternIndex & 1) == 0;
            bool sourceEndHasStrokedTraversal = false;
            PathFigure? activeDashFigure = null;
            var activeDashEnd = default(Vector2);
            var currentPoint = figure.StartPoint;
            var figureSegments = figure.Segments;

            for (int segmentIndex = 0; segmentIndex < figureSegments.Count; segmentIndex++)
            {
                var segment = figureSegments[segmentIndex];
                if (segment == null) return false;
                var segmentStart = currentPoint;
                bool startsInVisibleDash = (patternIndex & 1) == 0;
                if (!segment.IsStroked)
                {
                    if (dashedPath.Figures.Count == dashedFigureStartIndex)
                        sourceStartEligible = false;
                    sourceEndHasStrokedTraversal = false;
                    if (TryGetPathSegmentEndPoint(segment, out var skippedEndPoint))
                    {
                        currentPoint = skippedEndPoint;
                    }

                    patternIndex = pattern.InitialIndex;
                    distanceInPattern = pattern.InitialDistance;
                    activeDashFigure = null;
                    activeDashEnd = default;
                    continue;
                }

                switch (segment)
                {
                    case LineSegment line:
                        if (Vector2.DistanceSquared(segmentStart, line.Point) <= StrokeEpsilon * StrokeEpsilon)
                        {
                            currentPoint = line.Point;
                            continue;
                        }
                        AddDashedLineFigures(
                            dashedPath,
                            pattern,
                            segmentStart,
                            line.Point,
                            ref patternIndex,
                            ref distanceInPattern,
                            ref activeDashFigure,
                            ref activeDashEnd,
                            line.IsSmoothJoin);
                        currentPoint = line.Point;
                        break;

                    case QuadraticBezierSegment quadratic:
                        if (quadratic.ControlPoint == segmentStart && quadratic.Point == segmentStart)
                            continue;
                        if (BezierSegmentGeometry.TryCreateDashedQuadraticBezierSegments(
                                segmentStart,
                                quadratic,
                                pattern.Intervals,
                                patternIndex,
                                distanceInPattern,
                                out var quadraticSegments,
                                out patternIndex,
                                out distanceInPattern))
                        {
                            for (int dashIndex = 0; dashIndex < quadraticSegments.Length; dashIndex++)
                            {
                                var dashSegment = quadraticSegments[dashIndex];
                                PrepareCurveDashContinuation(ref activeDashFigure, dashSegment.Segment,
                                    dashIndex, startsInVisibleDash, quadratic.IsSmoothJoin);
                                AppendDashedSegment(
                                    dashedPath,
                                    ref activeDashFigure,
                                    ref activeDashEnd,
                                    dashSegment.Start,
                                    dashSegment.Segment);
                            }
                            if (quadraticSegments.Length == 0) activeDashFigure = null;
                        }
                        else return false;

                        currentPoint = quadratic.Point;
                        break;

                    case CubicBezierSegment cubic:
                        if (cubic.ControlPoint1 == segmentStart && cubic.ControlPoint2 == segmentStart
                            && cubic.Point == segmentStart) continue;
                        if (BezierSegmentGeometry.TryCreateDashedCubicBezierSegments(
                                segmentStart,
                                cubic,
                                pattern.Intervals,
                                patternIndex,
                                distanceInPattern,
                                out var cubicSegments,
                                out patternIndex,
                                out distanceInPattern))
                        {
                            for (int dashIndex = 0; dashIndex < cubicSegments.Length; dashIndex++)
                            {
                                var dashSegment = cubicSegments[dashIndex];
                                PrepareCurveDashContinuation(ref activeDashFigure, dashSegment.Segment,
                                    dashIndex, startsInVisibleDash, cubic.IsSmoothJoin);
                                AppendDashedSegment(
                                    dashedPath,
                                    ref activeDashFigure,
                                    ref activeDashEnd,
                                    dashSegment.Start,
                                    dashSegment.Segment);
                            }
                            if (cubicSegments.Length == 0) activeDashFigure = null;
                        }
                        else return false;

                        currentPoint = cubic.Point;
                        break;

                    case ArcSegment arc:
                        if (arc.Point == segmentStart && float.IsFinite(arc.Size.X) && float.IsFinite(arc.Size.Y)
                            && arc.Size.X >= 0 && arc.Size.Y >= 0 && float.IsFinite(arc.RotationAngle)
                            && (uint)arc.SweepDirection <= 1) continue;
                        if (ArcSegmentGeometry.TryCreateDashedArcSegments(
                                segmentStart,
                                arc,
                                pattern.Intervals,
                                patternIndex,
                                distanceInPattern,
                                out var arcSegments,
                                out patternIndex,
                                out distanceInPattern))
                        {
                            for (int dashIndex = 0; dashIndex < arcSegments.Length; dashIndex++)
                            {
                                var dashSegment = arcSegments[dashIndex];
                                PrepareCurveDashContinuation(ref activeDashFigure, dashSegment.Arc,
                                    dashIndex, startsInVisibleDash, arc.IsSmoothJoin);
                                AppendDashedSegment(
                                    dashedPath,
                                    ref activeDashFigure,
                                    ref activeDashEnd,
                                    dashSegment.Start,
                                    dashSegment.Arc);
                            }
                            if (arcSegments.Length == 0) activeDashFigure = null;
                        }
                        else return false;

                        currentPoint = arc.Point;
                        break;

                    default:
                        return false;
                }
                sourceEndHasStrokedTraversal = true;
                // Native curve_dash closes the run at every hidden interval or
                // visible interval boundary, even when a curve returns to the
                // same coordinate. Final phase, not positional equality, owns
                // continuation into the next source segment.
                if (segment is not LineSegment &&
                    ((patternIndex & 1) != 0 || distanceInPattern <= StrokeEpsilon))
                    activeDashFigure = null;
            }

            if (figure.IsClosed && Vector2.DistanceSquared(currentPoint, figure.StartPoint) > StrokeEpsilon * StrokeEpsilon)
            {
                AddDashedLineFigures(
                    dashedPath,
                    pattern,
                    currentPoint,
                    figure.StartPoint,
                    ref patternIndex,
                    ref distanceInPattern,
                    ref activeDashFigure,
                    ref activeDashEnd);
                sourceEndHasStrokedTraversal = true;
            }

            bool sourceEndEligible = sourceEndHasStrokedTraversal &&
                ((patternIndex & 1) == 0 ? distanceInPattern > StrokeEpsilon : distanceInPattern <= StrokeEpsilon);
            if (figure.IsClosed)
            {
                if (sourceStartEligible && sourceEndEligible)
                    MergeClosedDashSeam(
                        dashedPath,
                        dashedFigureStartIndex,
                        figure.StartPoint,
                        figureSegments.Count > 0 && figureSegments[0].IsSmoothJoin);
            }
            else
            {
                // Native terminal intervals own two directed caps even though
                // they have no centerline length. Keep that metadata separate
                // until one compound filled coverage path can be prepared.
                if (captureTerminalCaps && sourceEndHasStrokedTraversal && (patternIndex & 1) == 0
                    && distanceInPattern <= StrokeEpsilon
                    && (pen.DashCap != PenLineCap.Flat
                        || (figure.StrokeEndLineCap ?? pen.EndLineCap) != PenLineCap.Flat))
                {
                    if (figureSegments.Count == 0 || figureSegments[^1] is not LineSegment) return false;
                    var adjacent = figure.StartPoint;
                    if (figureSegments.Count > 1
                        && !TryGetPathSegmentEndPoint(figureSegments[^2], out adjacent)) return false;
                    (terminalCaps ??= new()).Add(new(currentPoint, adjacent, pen.DashCap,
                        figure.StrokeEndLineCap ?? pen.EndLineCap));
                }
                ApplyOpenDashEndpointCaps(
                    dashedPath,
                    dashedFigureStartIndex,
                    figure.StartPoint,
                    currentPoint,
                    figure.StrokeStartLineCap ?? pen.StartLineCap,
                    figure.StrokeEndLineCap ?? pen.EndLineCap,
                    pen.DashCap,
                    sourceStartEligible,
                    sourceEndEligible);
            }
        }

        return true;
    }

    private static void ApplyOpenDashEndpointCaps(
        PathGeometry dashedPath,
        int firstFigureIndex,
        Vector2 sourceStart,
        Vector2 sourceEnd,
        PenLineCap startLineCap,
        PenLineCap endLineCap,
        PenLineCap dashCap,
        bool sourceStartEligible,
        bool sourceEndEligible)
    {
        var figures = dashedPath.Figures;
        if ((uint)firstFigureIndex >= (uint)figures.Count)
        {
            return;
        }

        var firstFigure = figures[firstFigureIndex];
        if (sourceStartEligible && startLineCap != dashCap &&
            Vector2.DistanceSquared(firstFigure.StartPoint, sourceStart) <= StrokeEpsilon * StrokeEpsilon)
        {
            firstFigure.StrokeStartLineCap = startLineCap;
        }

        var lastFigure = figures[^1];
        if (sourceEndEligible && endLineCap != dashCap &&
            TryGetPathFigureEndPoint(lastFigure, out var lastEnd) &&
            Vector2.DistanceSquared(lastEnd, sourceEnd) <= StrokeEpsilon * StrokeEpsilon)
        {
            lastFigure.StrokeEndLineCap = endLineCap;
        }
    }

    private static void MergeClosedDashSeam(
        PathGeometry dashedPath,
        int firstFigureIndex,
        Vector2 seam,
        bool smoothJoin)
    {
        var figures = dashedPath.Figures;
        if ((uint)firstFigureIndex >= (uint)figures.Count)
        {
            return;
        }

        var firstFigure = figures[firstFigureIndex];
        var lastFigure = figures[^1];
        if (Vector2.DistanceSquared(firstFigure.StartPoint, seam) > StrokeEpsilon * StrokeEpsilon ||
            !TryGetPathFigureEndPoint(lastFigure, out var lastEnd) ||
            Vector2.DistanceSquared(lastEnd, seam) > StrokeEpsilon * StrokeEpsilon)
        {
            return;
        }

        if (ReferenceEquals(firstFigure, lastFigure))
        {
            // The drawn interval covers the complete contour. Closing the retained figure
            // produces the source seam join without synthesizing two coincident dash caps.
            firstFigure.IsClosed = true;
            firstFigure.Segments[0].IsSmoothJoin = smoothJoin;
            firstFigure.StrokeStartLineCap = null;
            firstFigure.StrokeEndLineCap = null;
            return;
        }

        // The final and initial drawn intervals are one cyclic run. Reuse both retained
        // segment lists and move the initial span behind the final span, preserving O(S)
        // construction while keeping cache hits allocation- and traversal-free.
        // The first segment originally began at a cap. Once the seam is joined,
        // restore the source's start-join flag on that now-interior segment.
        firstFigure.Segments[0].IsSmoothJoin = smoothJoin;
        lastFigure.Segments.AddRange(firstFigure.Segments);
        lastFigure.StrokeStartLineCap = null;
        lastFigure.StrokeEndLineCap = null;
        figures.RemoveAt(firstFigureIndex);
    }

    private static bool TryGetPathFigureEndPoint(PathFigure figure, out Vector2 endPoint)
    {
        endPoint = figure.StartPoint;
        var segments = figure.Segments;
        for (int segmentIndex = 0; segmentIndex < segments.Count; segmentIndex++)
        {
            if (TryGetPathSegmentEndPoint(segments[segmentIndex], out var segmentEnd))
            {
                endPoint = segmentEnd;
            }
        }

        return segments.Count > 0;
    }

    private static void AddDashedLineFigures(
        PathGeometry dashedPath,
        DashPattern pattern,
        Vector2 start,
        Vector2 end,
        ref int patternIndex,
        ref float distanceInPattern,
        ref PathFigure? activeDashFigure,
        ref Vector2 activeDashEnd,
        bool isSmoothJoin = false)
    {
        var intervals = pattern.Intervals;
        if (!DashPattern.TryValidateState(intervals, patternIndex, distanceInPattern))
        {
            return;
        }

        var localPatternIndex = patternIndex;
        var localDistanceInPattern = distanceInPattern;
        DashPattern.NormalizeState(intervals, ref localPatternIndex, ref localDistanceInPattern);

        var delta = end - start;
        var length = delta.Length();
        if (length <= StrokeEpsilon)
        {
            return;
        }

        var direction = delta / length;
        var distance = 0.0f;
        while (distance < length - StrokeEpsilon)
        {
            var remainingInElement = intervals[localPatternIndex] - localDistanceInPattern;
            var step = MathF.Min(remainingInElement, length - distance);
            bool visible = (localPatternIndex & 1) == 0;
            if (visible && step > StrokeEpsilon)
            {
                AppendDashedSegment(
                    dashedPath,
                    ref activeDashFigure,
                    ref activeDashEnd,
                    start + direction * distance,
                    new LineSegment(
                        start + direction * (distance + step),
                        isSmoothJoin: distance <= StrokeEpsilon && isSmoothJoin));
            }

            // Position equality alone does not prove dash continuity: a hidden
            // loop can return to the previous endpoint. Native run construction
            // ends the active run at an interval boundary even at that position.
            if (!visible || step >= remainingInElement - StrokeEpsilon)
            {
                activeDashFigure = null;
                activeDashEnd = default;
            }

            DashPattern.Advance(
                intervals,
                ref localPatternIndex,
                ref localDistanceInPattern,
                remainingInElement,
                step);
            distance += step;
        }

        patternIndex = localPatternIndex;
        distanceInPattern = localDistanceInPattern;
    }

    private static void PrepareCurveDashContinuation(ref PathFigure? activeDashFigure,
        PathSegment segment, int dashIndex, bool startsInVisibleDash, bool sourceSmoothJoin)
    {
        // Each emitted curve span is a distinct visible interval. Only the
        // first span beginning at the source segment can continue a prior run.
        bool atSourceStart = dashIndex == 0 && startsInVisibleDash;
        if (!atSourceStart) activeDashFigure = null;
        segment.IsSmoothJoin = atSourceStart && sourceSmoothJoin;
    }

    private static void AppendDashedSegment(
        PathGeometry dashedPath,
        ref PathFigure? activeDashFigure,
        ref Vector2 activeDashEnd,
        Vector2 start,
        PathSegment segment)
    {
        if (!TryGetPathSegmentEndPoint(segment, out var endPoint)) return;
        // Coincident endpoints do not make a Bézier or elliptical curve
        // constant. Preserve its controls/analytic span rather than dropping it.
        if (segment is LineSegment &&
            Vector2.DistanceSquared(start, endPoint) <= StrokeEpsilon * StrokeEpsilon)
        {
            return;
        }

        segment.IsStroked = true;
        if (activeDashFigure != null &&
            Vector2.DistanceSquared(activeDashEnd, start) <= StrokeEpsilon * StrokeEpsilon)
        {
            activeDashFigure.Segments.Add(segment);
            activeDashEnd = endPoint;
            return;
        }

        segment.IsSmoothJoin = false;
        var figure = new PathFigure(start)
        {
            IsClosed = false,
            IsFilled = false
        };
        figure.Segments.Add(segment);
        dashedPath.Figures.Add(figure);
        activeDashFigure = figure;
        activeDashEnd = endPoint;
    }

    internal static Pen CreateUndashedPen(Pen pen)
    {
        return CreateUndashedPen(pen, pen.Thickness);
    }

    internal static Pen CreateUndashedPen(Pen pen, float localThickness)
    {
        return new Pen(
            pen.Brush,
            pen.IsHairline ? Pen.HairlineThickness : localThickness,
            pen.LineJoin,
            pen.MiterLimit,
            pen.DashCap,
            pen.DashCap,
            pen.DashCap,
            strokeTransformMode: pen.StrokeTransformMode)
        {
            ClipMiterAtLimit = pen.ClipMiterAtLimit,
            UseWpfJoinSemantics = pen.UseWpfJoinSemantics
        };
    }

    private static Pen CreatePenWithThickness(Pen pen, float localThickness)
    {
        return new Pen(
            pen.Brush,
            localThickness,
            pen.LineJoin,
            pen.MiterLimit,
            pen.StartLineCap,
            pen.EndLineCap,
            pen.DashCap,
            pen.DashArray,
            pen.DashOffset,
            pen.StrokeTransformMode)
        {
            ClipMiterAtLimit = pen.ClipMiterAtLimit,
            UseWpfJoinSemantics = pen.UseWpfJoinSemantics
        };
    }

    private static int CountStrokeSegmentJoinTriangleBudget(PathFigure figure)
    {
        int joinCount = 0;
        var currentPoint = figure.StartPoint;
        var hasFirstSegmentStartDirection = false;
        var hasPreviousSegmentEndDirection = false;
        var isFirstSegment = true;

        var figureSegments = figure.Segments;
        for (int segmentIndex = 0; segmentIndex < figureSegments.Count; segmentIndex++)
        {
            var segment = figureSegments[segmentIndex];
            var segmentStart = currentPoint;
            if (!segment.IsStroked)
            {
                if (TryGetPathSegmentEndPoint(segment, out var skippedSegmentEndPoint))
                {
                    currentPoint = skippedSegmentEndPoint;
                }

                hasFirstSegmentStartDirection = false;
                hasPreviousSegmentEndDirection = false;
                isFirstSegment = true;
                continue;
            }

            var hasSegmentStartDirection = TryGetPathSegmentStartDirection(segment, segmentStart, out var segmentStartDirection);
            var hasSegmentEndDirection = TryGetPathSegmentEndDirection(segment, segmentStart, out _);
            if (!hasSegmentStartDirection &&
                !hasSegmentEndDirection &&
                TryGetPathSegmentEndPoint(segment, out var degenerateEndPoint) &&
                Vector2.DistanceSquared(segmentStart, degenerateEndPoint) <= StrokeEpsilon * StrokeEpsilon)
            {
                currentPoint = degenerateEndPoint;
                continue;
            }

            if (isFirstSegment && hasSegmentStartDirection)
            {
                hasFirstSegmentStartDirection = true;
            }

            if (!isFirstSegment &&
                hasPreviousSegmentEndDirection &&
                hasSegmentStartDirection)
            {
                joinCount++;
            }

            if (hasSegmentEndDirection)
            {
                hasPreviousSegmentEndDirection = true;
            }
            else
            {
                hasPreviousSegmentEndDirection = false;
            }

            if (TryGetPathSegmentEndPoint(segment, out var segmentEndPoint))
            {
                currentPoint = segmentEndPoint;
            }

            isFirstSegment = false;
        }

        if (figure.IsClosed && hasFirstSegmentStartDirection)
        {
            if (currentPoint != figure.StartPoint)
            {
                if (TrySelectDirection(out _, figure.StartPoint - currentPoint))
                {
                    if (hasPreviousSegmentEndDirection)
                    {
                        joinCount++;
                    }

                    joinCount++;
                }
            }
            else if (hasPreviousSegmentEndDirection)
            {
                joinCount++;
            }
        }

        return joinCount * StrokeJoinGeometry.MaxTrianglesPerJoin;
    }

    private static int CountStrokeSegmentCapTriangleBudget(PathFigure figure, PenLineCap startLineCap, PenLineCap endLineCap)
    {
        if (figure.IsClosed || (startLineCap == PenLineCap.Flat && endLineCap == PenLineCap.Flat))
        {
            return 0;
        }

        var currentPoint = figure.StartPoint;
        var isFirstSegmentInSubpath = true;
        var pendingEndCap = false;
        var hasDegenerateStrokeCandidate = false;
        var capCount = 0;

        var figureSegments = figure.Segments;
        for (int segmentIndex = 0; segmentIndex < figureSegments.Count; segmentIndex++)
        {
            var segment = figureSegments[segmentIndex];
            if (!segment.IsStroked)
            {
                if (pendingEndCap && endLineCap != PenLineCap.Flat)
                {
                    capCount++;
                }
                else if (hasDegenerateStrokeCandidate)
                {
                    if (startLineCap != PenLineCap.Flat)
                    {
                        capCount++;
                    }

                    if (endLineCap != PenLineCap.Flat)
                    {
                        capCount++;
                    }
                }

                pendingEndCap = false;
                hasDegenerateStrokeCandidate = false;
                isFirstSegmentInSubpath = true;
                if (TryGetPathSegmentEndPoint(segment, out var skippedSegmentEndPoint))
                {
                    currentPoint = skippedSegmentEndPoint;
                }

                continue;
            }

            var hasSegmentStartDirection = TryGetPathSegmentStartDirection(segment, currentPoint, out _);
            var hasSegmentEndDirection = TryGetPathSegmentEndDirection(segment, currentPoint, out _);
            if (!hasSegmentStartDirection &&
                !hasSegmentEndDirection &&
                TryGetPathSegmentEndPoint(segment, out var degenerateEndPoint) &&
                Vector2.DistanceSquared(currentPoint, degenerateEndPoint) <= StrokeEpsilon * StrokeEpsilon)
            {
                if (isFirstSegmentInSubpath)
                {
                    hasDegenerateStrokeCandidate = true;
                }

                currentPoint = degenerateEndPoint;
                continue;
            }

            hasDegenerateStrokeCandidate = false;
            if (isFirstSegmentInSubpath &&
                startLineCap != PenLineCap.Flat &&
                hasSegmentStartDirection)
            {
                capCount++;
            }

            pendingEndCap = hasSegmentEndDirection;
            if (TryGetPathSegmentEndPoint(segment, out var segmentEndPoint))
            {
                currentPoint = segmentEndPoint;
            }

            isFirstSegmentInSubpath = false;
        }

        if (pendingEndCap && endLineCap != PenLineCap.Flat)
        {
            capCount++;
        }
        else if (hasDegenerateStrokeCandidate)
        {
            if (startLineCap != PenLineCap.Flat)
            {
                capCount++;
            }

            if (endLineCap != PenLineCap.Flat)
            {
                capCount++;
            }
        }

        return capCount * StrokeCapGeometry.MaxTrianglesPerCap;
    }

    private static void AppendStrokeLineVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        Vector4 penSolidColor,
        float penBrushIdx,
        float thickness,
        Vector2 startPoint,
        Vector2 endPoint,
        bool isEdgeAliased)
    {
        uint idxStart = (uint)currentVertexCount;
        var lineShapeType = EncodeShapeType(isEdgeAliased, 3f);

        verticesSpan[currentVertexCount++] = new VectorVertex(startPoint, penSolidColor, startPoint, penBrushIdx, endPoint, 1f, thickness, lineShapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(startPoint, penSolidColor, startPoint, penBrushIdx, endPoint, -1f, thickness, lineShapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(endPoint, penSolidColor, startPoint, penBrushIdx, endPoint, 1f, thickness, lineShapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(endPoint, penSolidColor, startPoint, penBrushIdx, endPoint, -1f, thickness, lineShapeType);

        indicesSpan[currentIndexCount++] = idxStart;
        indicesSpan[currentIndexCount++] = idxStart + 1;
        indicesSpan[currentIndexCount++] = idxStart + 2;

        indicesSpan[currentIndexCount++] = idxStart + 1;
        indicesSpan[currentIndexCount++] = idxStart + 3;
        indicesSpan[currentIndexCount++] = idxStart + 2;
    }

    private static void AppendAffineStrokeLineVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        Vector4 penSolidColor,
        float penBrushIdx,
        float localThickness,
        Vector2 localStart,
        Vector2 localEnd,
        Matrix4x4 transform,
        bool isEdgeAliased)
    {
        var delta = localEnd - localStart;
        var length = delta.Length();
        if (!float.IsFinite(length) || length <= StrokeEpsilon)
        {
            return;
        }

        var direction = delta / length;
        var normal = new Vector2(-direction.Y, direction.X) * (localThickness * 0.5f);
        var p0 = Vector2.Transform(localStart + normal, transform);
        var p1 = Vector2.Transform(localEnd + normal, transform);
        var p2 = Vector2.Transform(localEnd - normal, transform);
        var p3 = Vector2.Transform(localStart - normal, transform);

        AppendStrokeQuadrilateralVertices(
            verticesSpan,
            indicesSpan,
            ref currentVertexCount,
            ref currentIndexCount,
            penBrushIdx,
            p0,
            p1,
            p2,
            p3,
            isEdgeAliased);
    }

    private static void AppendAffineStrokeQuadraticVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float penBrushIdx,
        float localThickness,
        Vector2 start,
        Vector2 control,
        Vector2 end,
        Matrix4x4 transform,
        bool isEdgeAliased,
        int segmentCount)
    {
        var previousPoint = start;
        var previousTangent = GetQuadraticTangent(start, control, end, 0f);

        for (var i = 1; i <= segmentCount; i++)
        {
            var t = (float)i / segmentCount;
            var point = BezierSegmentGeometry.EvaluateQuadratic(start, control, end, t);
            var tangent = GetQuadraticTangent(start, control, end, t);
            AppendAffineStrokeCurveSection(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                localThickness,
                previousPoint,
                point,
                previousTangent,
                tangent,
                transform,
                isEdgeAliased,
                isFirstSection: i == 1,
                isLastSection: i == segmentCount);
            previousPoint = point;
            previousTangent = tangent;
        }
    }

    internal static int GetAffineQuadraticSegmentCount(
        Vector2 start,
        Vector2 control,
        Vector2 end,
        Matrix4x4 transform)
    {
        Vector2 p0 = Vector2.Transform(start, transform);
        Vector2 p1 = Vector2.Transform(control, transform);
        Vector2 p2 = Vector2.Transform(end, transform);
        double curvature = Length(
            (double)p0.X - (2d * p1.X) + p2.X,
            (double)p0.Y - (2d * p1.Y) + p2.Y);
        return ResolveAffineBezierSegmentCount(
            curvature / (4d * AffineBezierMaxDeviceError));
    }

    internal static int GetAffineCubicSegmentCount(
        Vector2 start,
        Vector2 control1,
        Vector2 control2,
        Vector2 end,
        Matrix4x4 transform)
    {
        Vector2 p0 = Vector2.Transform(start, transform);
        Vector2 p1 = Vector2.Transform(control1, transform);
        Vector2 p2 = Vector2.Transform(control2, transform);
        Vector2 p3 = Vector2.Transform(end, transform);
        double firstCurvature = Length(
            (double)p0.X - (2d * p1.X) + p2.X,
            (double)p0.Y - (2d * p1.Y) + p2.Y);
        double secondCurvature = Length(
            (double)p1.X - (2d * p2.X) + p3.X,
            (double)p1.Y - (2d * p2.Y) + p3.Y);
        double curvature = Math.Max(firstCurvature, secondCurvature);
        return ResolveAffineBezierSegmentCount(
            (0.75d * curvature) / AffineBezierMaxDeviceError);
    }

    private static int ResolveAffineBezierSegmentCount(double squaredCount)
    {
        if (!double.IsFinite(squaredCount))
            return MaximumAffineBezierSegments;
        if (squaredCount <= MinimumAffineBezierSegments * MinimumAffineBezierSegments)
            return MinimumAffineBezierSegments;
        if (squaredCount >= MaximumAffineBezierSegments * MaximumAffineBezierSegments)
            return MaximumAffineBezierSegments;

        return (int)Math.Ceiling(Math.Sqrt(squaredCount));
    }

    private static double Length(double x, double y) =>
        Math.Sqrt((x * x) + (y * y));

    private static void AppendAffineStrokeCubicVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float penBrushIdx,
        float localThickness,
        Vector2 start,
        Vector2 control1,
        Vector2 control2,
        Vector2 end,
        Matrix4x4 transform,
        bool isEdgeAliased,
        int segmentCount)
    {
        var previousPoint = start;
        var previousTangent = GetCubicTangent(start, control1, control2, end, 0f);

        for (var i = 1; i <= segmentCount; i++)
        {
            var t = (float)i / segmentCount;
            var point = BezierSegmentGeometry.EvaluateCubic(start, control1, control2, end, t);
            var tangent = GetCubicTangent(start, control1, control2, end, t);
            AppendAffineStrokeCurveSection(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                localThickness,
                previousPoint,
                point,
                previousTangent,
                tangent,
                transform,
                isEdgeAliased,
                isFirstSection: i == 1,
                isLastSection: i == segmentCount);
            previousPoint = point;
            previousTangent = tangent;
        }
    }

    private static void AppendAffineStrokeCurveSection(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float penBrushIdx,
        float localThickness,
        Vector2 localStart,
        Vector2 localEnd,
        Vector2 startTangent,
        Vector2 endTangent,
        Matrix4x4 transform,
        bool isEdgeAliased,
        bool isFirstSection,
        bool isLastSection)
    {
        var chord = localEnd - localStart;
        if (!TryNormalizeStrokeDirection(startTangent, chord, out var startDirection) ||
            !TryNormalizeStrokeDirection(endTangent, chord, out var endDirection))
        {
            return;
        }

        var radius = localThickness * 0.5f;
        var startNormal = new Vector2(-startDirection.Y, startDirection.X) * radius;
        var endNormal = new Vector2(-endDirection.Y, endDirection.X) * radius;
        var p0 = Vector2.Transform(localStart + startNormal, transform);
        var p1 = Vector2.Transform(localEnd + endNormal, transform);
        var p2 = Vector2.Transform(localEnd - endNormal, transform);
        var p3 = Vector2.Transform(localStart - startNormal, transform);
        var shapeType = isFirstSection
            ? isLastSection
                ? QuadrilateralSdfShapeType
                : QuadrilateralStripStartSdfShapeType
            : isLastSection
                ? QuadrilateralStripEndSdfShapeType
                : QuadrilateralStripSdfShapeType;

        AppendStrokeQuadrilateralVertices(
            verticesSpan,
            indicesSpan,
            ref currentVertexCount,
            ref currentIndexCount,
            penBrushIdx,
            p0,
            p1,
            p2,
            p3,
            isEdgeAliased,
            shapeType);
    }

    private static bool TryNormalizeStrokeDirection(
        Vector2 direction,
        Vector2 fallback,
        out Vector2 normalized)
    {
        var length = direction.Length();
        if (!float.IsFinite(length) || length <= StrokeEpsilon)
        {
            direction = fallback;
            length = direction.Length();
        }

        if (!float.IsFinite(length) || length <= StrokeEpsilon)
        {
            normalized = default;
            return false;
        }

        normalized = direction / length;
        return true;
    }

    private static Vector2 GetQuadraticTangent(Vector2 p0, Vector2 p1, Vector2 p2, float t)
    {
        return 2f * ((1f - t) * (p1 - p0) + t * (p2 - p1));
    }

    private static Vector2 GetCubicTangent(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        var inverse = 1f - t;
        return 3f * (
            inverse * inverse * (p1 - p0) +
            2f * inverse * t * (p2 - p1) +
            t * t * (p3 - p2));
    }

    private static void AppendStrokeQuadrilateralVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float penBrushIdx,
        Vector2 p0,
        Vector2 p1,
        Vector2 p2,
        Vector2 p3,
        bool isEdgeAliased,
        float shapeType = QuadrilateralSdfShapeType)
    {
        var edge0 = p1 - p0;
        var edge1 = p2 - p0;
        var area = edge0.X * edge1.Y - edge0.Y * edge1.X;
        if (!float.IsFinite(area) || MathF.Abs(area) <= StrokeEpsilon)
        {
            return;
        }

        const float padding = 1.5f;
        var min = Vector2.Min(Vector2.Min(p0, p1), Vector2.Min(p2, p3)) - new Vector2(padding);
        var max = Vector2.Max(Vector2.Max(p0, p1), Vector2.Max(p2, p3)) + new Vector2(padding);
        if (!IsFinite(min) || !IsFinite(max))
        {
            return;
        }

        var firstPoints = new Vector4(p0.X, p0.Y, p1.X, p1.Y);
        shapeType = EncodeShapeType(isEdgeAliased, shapeType);
        var index = (uint)currentVertexCount;

        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(min.X, min.Y), firstPoints, new Vector2(min.X, min.Y), penBrushIdx, p2, p3.X, p3.Y, shapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(max.X, min.Y), firstPoints, new Vector2(max.X, min.Y), penBrushIdx, p2, p3.X, p3.Y, shapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(max.X, max.Y), firstPoints, new Vector2(max.X, max.Y), penBrushIdx, p2, p3.X, p3.Y, shapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(min.X, max.Y), firstPoints, new Vector2(min.X, max.Y), penBrushIdx, p2, p3.X, p3.Y, shapeType);

        indicesSpan[currentIndexCount++] = index;
        indicesSpan[currentIndexCount++] = index + 1;
        indicesSpan[currentIndexCount++] = index + 2;
        indicesSpan[currentIndexCount++] = index;
        indicesSpan[currentIndexCount++] = index + 2;
        indicesSpan[currentIndexCount++] = index + 3;
    }

    internal static bool RequiresAffineStrokeGeometry(Matrix4x4 transform)
    {
        var axisX = new Vector2(transform.M11, transform.M12);
        var axisY = new Vector2(transform.M21, transform.M22);
        var lengthX = axisX.Length();
        var lengthY = axisY.Length();
        if (!float.IsFinite(lengthX) || !float.IsFinite(lengthY) ||
            lengthX <= StrokeEpsilon || lengthY <= StrokeEpsilon)
        {
            return false;
        }

        var scale = MathF.Max(lengthX, lengthY);
        var lengthTolerance = scale * 0.0001f;
        var dotTolerance = lengthX * lengthY * 0.0001f;
        return MathF.Abs(lengthX - lengthY) > lengthTolerance ||
            MathF.Abs(Vector2.Dot(axisX, axisY)) > dotTolerance;
    }

    private static bool AppendAffineStrokeArcVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float penBrushIdx,
        float localThickness,
        Vector2 segmentStart,
        ArcSegment arc,
        Matrix4x4 transform,
        bool isEdgeAliased)
    {
        if (!ArcSegmentGeometry.TryCreateShaderParameters(
                segmentStart,
                arc,
                Matrix4x4.Identity,
                out var parameters))
        {
            return false;
        }

        var segmentCount = ArcSegmentGeometry.CountFlattenedSegments(
            segmentStart,
            arc,
            AffineStrokeArcMaxAngleRadians);
        if (segmentCount <= 0)
        {
            return false;
        }

        var traversalDirection = MathF.CopySign(1f, parameters.DeltaTheta);
        var previousPoint = segmentStart;
        var previousTangent = EvaluateArcTangent(parameters, parameters.Theta1) * traversalDirection;

        for (var i = 1; i <= segmentCount; i++)
        {
            var t = (float)i / segmentCount;
            var theta = parameters.Theta1 + t * parameters.DeltaTheta;
            var point = i == segmentCount ? arc.Point : EvaluateArcPoint(parameters, theta);
            var tangent = EvaluateArcTangent(parameters, theta) * traversalDirection;
            AppendAffineStrokeCurveSection(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                localThickness,
                previousPoint,
                point,
                previousTangent,
                tangent,
                transform,
                isEdgeAliased,
                isFirstSection: i == 1,
                isLastSection: i == segmentCount);
            previousPoint = point;
            previousTangent = tangent;
        }

        return true;
    }

    private static Vector2 EvaluateArcPoint(ArcShaderParameters parameters, float theta) =>
        parameters.Center + parameters.AxisX * MathF.Cos(theta) + parameters.AxisY * MathF.Sin(theta);

    private static Vector2 EvaluateArcTangent(ArcShaderParameters parameters, float theta) =>
        -parameters.AxisX * MathF.Sin(theta) + parameters.AxisY * MathF.Cos(theta);

    private static bool AppendStrokeArcVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float penBrushIdx,
        float thickness,
        Vector2 segmentStart,
        ArcSegment arc,
        Matrix4x4 transform,
        bool isEdgeAliased)
    {
        return AppendStrokeArcSdfVertices(
            verticesSpan,
            indicesSpan,
            ref currentVertexCount,
            ref currentIndexCount,
            penBrushIdx,
            thickness,
            segmentStart,
            arc,
            transform,
            isEdgeAliased);
    }

    private static bool AppendStrokeArcSdfVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float penBrushIdx,
        float thickness,
        Vector2 segmentStart,
        ArcSegment arc,
        Matrix4x4 transform,
        bool isEdgeAliased)
    {
        if (!CanUseArcSdfStroke(segmentStart, arc, transform) ||
            !ArcSegmentGeometry.TryCreateShaderParameters(
                segmentStart,
                arc,
                transform,
                out var arcParameters))
        {
            return false;
        }

        // A Skia zero-width stroke is encoded as a negative sentinel, but its
        // raster footprint is one framebuffer pixel. Keep the retained arc
        // quad large enough for half that pixel plus the calibrated 1.5-pixel
        // antialias fringe. Late affine transforms conservatively enlarge this
        // two-unit local halo in Vector.wgsl using sigma_min.
        float retainedDeviceThickness = thickness < Pen.HairlineThickness
            ? -thickness - 1f
            : thickness;
        float pad = thickness == Pen.HairlineThickness
            ? 2.0f
            : retainedDeviceThickness * 0.5f + 2.0f;
        if (!TryGetTransformedArcBounds(segmentStart, arc, transform, pad, out Vector2 min, out Vector2 max))
        {
            Vector2 extent = new(
                MathF.Abs(arcParameters.AxisX.X) + MathF.Abs(arcParameters.AxisY.X) + pad,
                MathF.Abs(arcParameters.AxisX.Y) + MathF.Abs(arcParameters.AxisY.Y) + pad);
            min = arcParameters.Center - extent;
            max = arcParameters.Center + extent;
        }

        if (!IsFinite(min) ||
            !IsFinite(max) ||
            min.X >= max.X ||
            min.Y >= max.Y)
        {
            return false;
        }

        uint idxStart = (uint)currentVertexCount;
        var arcShapeType = EncodeShapeType(isEdgeAliased, ArcSdfShapeType);
        var shaderParameters = new Vector4(
            arcParameters.Center.X,
            arcParameters.Center.Y,
            arcParameters.Theta1,
            arcParameters.DeltaTheta);

        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(min.X, min.Y),
            shaderParameters,
            arcParameters.AxisX,
            penBrushIdx,
            arcParameters.AxisY,
            0f,
            thickness,
            arcShapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(max.X, min.Y),
            shaderParameters,
            arcParameters.AxisX,
            penBrushIdx,
            arcParameters.AxisY,
            0f,
            thickness,
            arcShapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(max.X, max.Y),
            shaderParameters,
            arcParameters.AxisX,
            penBrushIdx,
            arcParameters.AxisY,
            0f,
            thickness,
            arcShapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(min.X, max.Y),
            shaderParameters,
            arcParameters.AxisX,
            penBrushIdx,
            arcParameters.AxisY,
            0f,
            thickness,
            arcShapeType);

        indicesSpan[currentIndexCount++] = idxStart;
        indicesSpan[currentIndexCount++] = idxStart + 1;
        indicesSpan[currentIndexCount++] = idxStart + 2;

        indicesSpan[currentIndexCount++] = idxStart;
        indicesSpan[currentIndexCount++] = idxStart + 2;
        indicesSpan[currentIndexCount++] = idxStart + 3;

        return true;
    }

    private static bool CanUseArcSdfStroke(Vector2 segmentStart, ArcSegment arc, Matrix4x4 transform)
    {
        if (!ArcSegmentGeometry.TryCreateShaderParameters(segmentStart, arc, transform, out var arcParameters))
        {
            return false;
        }

        float determinant = arcParameters.AxisX.X * arcParameters.AxisY.Y -
                            arcParameters.AxisX.Y * arcParameters.AxisY.X;
        return float.IsFinite(determinant) && MathF.Abs(determinant) > 0.0001f;
    }

    private static bool TryGetTransformedArcBounds(
        Vector2 segmentStart,
        ArcSegment arc,
        Matrix4x4 transform,
        float padding,
        out Vector2 min,
        out Vector2 max)
    {
        min = default;
        max = default;
        if (!ArcSegmentGeometry.TryCreateShaderParameters(
                segmentStart,
                arc,
                transform,
                out ArcShaderParameters parameters) ||
            !ArcSegmentGeometry.TryGetArcBounds(parameters, out min, out max))
        {
            return false;
        }

        var pad = new Vector2(padding, padding);
        min -= pad;
        max += pad;
        return true;
    }

    private static void AppendPathStrokeSegmentJoinTriangles(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        Pen pen,
        Vector4 penSolidColor,
        float penBrushIdx,
        float localThickness,
        Vector2 localJoinPoint,
        Vector2 localIncomingDirection,
        Vector2 localOutgoingDirection,
        Matrix4x4 transform,
        bool useAffineStrokeGeometry,
        bool isEdgeAliased,
        bool isSmoothJoin)
    {
        if (pen.IsHairline || pen.IsFixed)
        {
            AppendDeviceStrokeJoinVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                pen.LineJoin,
                pen.MiterLimit,
                pen.ClipMiterAtLimit,
                localJoinPoint,
                localIncomingDirection,
                localOutgoingDirection,
                transform,
                isEdgeAliased,
                isSmoothJoin,
                pen.IsHairline
                    ? Pen.HairlineThickness
                    : EncodeFixedDeviceStrokeThickness(pen.Thickness));
            return;
        }

        if (useAffineStrokeGeometry)
        {
            AppendAffineStrokeSegmentJoinTriangles(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                pen,
                penBrushIdx,
                localThickness,
                localJoinPoint,
                localIncomingDirection,
                localOutgoingDirection,
                transform,
                isEdgeAliased,
                isSmoothJoin);
            return;
        }

        AppendStrokeSegmentJoinTriangles(
            verticesSpan,
            indicesSpan,
            ref currentVertexCount,
            ref currentIndexCount,
            pen,
            localThickness * TransformMetrics.GetStrokeScale(transform),
            penSolidColor,
            penBrushIdx,
            Vector2.Transform(localJoinPoint, transform),
            TransformDirection(localIncomingDirection, transform),
            TransformDirection(localOutgoingDirection, transform),
            isEdgeAliased,
            isSmoothJoin);
    }

    private static void AppendAffineStrokeSegmentJoinTriangles(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        Pen pen,
        float penBrushIdx,
        float localThickness,
        Vector2 localJoinPoint,
        Vector2 localIncomingDirection,
        Vector2 localOutgoingDirection,
        Matrix4x4 transform,
        bool isEdgeAliased,
        bool isSmoothJoin)
    {
        Span<StrokeJoinTriangle> localTriangles =
            stackalloc StrokeJoinTriangle[StrokeJoinGeometry.MaxTrianglesPerJoin];
        int localTriangleCount = pen.UseWpfJoinSemantics
            ? StrokeJoinGeometry.WriteDirectionalJoin(localTriangles, pen, localThickness,
                localJoinPoint, localIncomingDirection, localOutgoingDirection, isSmoothJoin)
            : StrokeJoinGeometry.WriteLineJoin(localTriangles, pen, localThickness,
                localJoinPoint - localIncomingDirection, localJoinPoint,
                localJoinPoint + localOutgoingDirection, isSmoothJoin);

        var generatedTriangles = localTriangles[..localTriangleCount];
        for (var triangleIndex = 0; triangleIndex < generatedTriangles.Length; triangleIndex++)
        {
            var localTriangle = generatedTriangles[triangleIndex];
            var transformedTriangle = new StrokeJoinTriangle(
                Vector2.Transform(localTriangle.P0, transform),
                Vector2.Transform(localTriangle.P1, transform),
                Vector2.Transform(localTriangle.P2, transform));
            var edgeMasks = GetStrokeJoinTopologyEdgeMasks(
                pen.UseWpfJoinSemantics && isSmoothJoin ? PenLineJoin.Round : pen.LineJoin,
                generatedTriangles.Length,
                triangleIndex);
            AppendStrokeTriangleVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                transformedTriangle,
                edgeMasks.Exterior,
                edgeMasks.OwnedInternal,
                isEdgeAliased);
        }
    }

    private static void AppendPathStrokeSegmentCapTriangles(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        Vector4 penSolidColor,
        float penBrushIdx,
        float localThickness,
        Vector2 localCenter,
        Vector2 localDirectionAlongPath,
        Matrix4x4 transform,
        bool useAffineStrokeGeometry,
        bool isHairline,
        bool isFixedDevice,
        float deviceThickness,
        bool isEdgeAliased,
        bool isStart,
        PenLineCap lineCap)
    {
        if (isHairline || isFixedDevice)
        {
            AppendDeviceStrokeCapVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                lineCap,
                localCenter,
                localDirectionAlongPath,
                transform,
                isEdgeAliased,
                isStart,
                isFullCap: false,
                isHairline
                    ? Pen.HairlineThickness
                    : EncodeFixedDeviceStrokeThickness(deviceThickness));
            return;
        }

        if (useAffineStrokeGeometry)
        {
            AppendAffineStrokeSegmentCapTriangles(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                lineCap,
                penBrushIdx,
                localThickness,
                localCenter,
                localDirectionAlongPath,
                transform,
                isEdgeAliased,
                isStart);
            return;
        }

        AppendStrokeSegmentCapTriangles(
            verticesSpan,
            indicesSpan,
            ref currentVertexCount,
            ref currentIndexCount,
            lineCap,
            localThickness * TransformMetrics.GetStrokeScale(transform),
            penSolidColor,
            penBrushIdx,
            Vector2.Transform(localCenter, transform),
            TransformDirection(localDirectionAlongPath, transform),
            isEdgeAliased,
            isStart);
    }

    private static void AppendDeviceStrokeCapVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float penBrushIdx,
        PenLineCap lineCap,
        Vector2 localCenter,
        Vector2 localDirectionAlongPath,
        Matrix4x4 transform,
        bool isEdgeAliased,
        bool isStart,
        bool isFullCap,
        float encodedThickness)
    {
        if (lineCap is not (
            PenLineCap.Square or
            PenLineCap.Round or
            PenLineCap.Triangle))
        {
            return;
        }

        var center = Vector2.Transform(localCenter, transform);
        var direction = TransformDirection(localDirectionAlongPath, transform);
        if (!IsFinite(center) ||
            !IsFinite(direction) ||
            direction.LengthSquared() <= StrokeEpsilon * StrokeEpsilon)
        {
            return;
        }

        var index = (uint)currentVertexCount;
        var descriptor = new VectorVertex(
            center,
            new Vector4(
                (float)lineCap,
                isStart ? 1f : 0f,
                isFullCap ? 1f : 0f,
                0f),
            direction,
            penBrushIdx,
            new Vector2(index, 0f),
            0f,
            encodedThickness,
            EncodeShapeType(isEdgeAliased, HairlineCapShapeType));
        verticesSpan.Slice(currentVertexCount, 4).Fill(descriptor);
        currentVertexCount += 4;
        AppendHairlineAdornmentIndices(
            indicesSpan,
            ref currentIndexCount,
            index);
    }

    private static void AppendDeviceStrokeJoinVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float penBrushIdx,
        PenLineJoin lineJoin,
        float miterLimit,
        bool clipMiterAtLimit,
        Vector2 localJoinPoint,
        Vector2 localIncomingDirection,
        Vector2 localOutgoingDirection,
        Matrix4x4 transform,
        bool isEdgeAliased,
        bool isSmoothJoin,
        float encodedThickness)
    {
        if (isSmoothJoin)
        {
            return;
        }

        var joinPoint = Vector2.Transform(localJoinPoint, transform);
        var incomingDirection = TransformDirection(localIncomingDirection, transform);
        var outgoingDirection = TransformDirection(localOutgoingDirection, transform);
        if (!IsFinite(joinPoint) ||
            !IsFinite(incomingDirection) ||
            !IsFinite(outgoingDirection) ||
            incomingDirection.LengthSquared() <= StrokeEpsilon * StrokeEpsilon ||
            outgoingDirection.LengthSquared() <= StrokeEpsilon * StrokeEpsilon)
        {
            return;
        }

        var index = (uint)currentVertexCount;
        var resolvedJoin = lineJoin switch
        {
            PenLineJoin.Miter => PenLineJoin.Miter,
            PenLineJoin.Bevel => PenLineJoin.Bevel,
            PenLineJoin.Round => PenLineJoin.Round,
            PenLineJoin.MiterOrBevel => PenLineJoin.MiterOrBevel,
            _ => throw new ArgumentOutOfRangeException(nameof(lineJoin))
        };
        var resolvedMiterLimit = float.IsFinite(miterLimit) && miterLimit >= 1f
            ? miterLimit
            : 1f;
        var descriptor = new VectorVertex(
            joinPoint,
            new Vector4(
                (float)resolvedJoin,
                resolvedMiterLimit,
                index,
                resolvedJoin == PenLineJoin.Miter && clipMiterAtLimit ? 1f : 0f),
            incomingDirection,
            penBrushIdx,
            outgoingDirection,
            0f,
            encodedThickness,
            EncodeShapeType(isEdgeAliased, HairlineJoinShapeType));
        verticesSpan.Slice(currentVertexCount, 4).Fill(descriptor);
        currentVertexCount += 4;
        AppendHairlineAdornmentIndices(
            indicesSpan,
            ref currentIndexCount,
            index);
    }

    private static void AppendHairlineAdornmentIndices(
        Span<uint> indicesSpan,
        ref int currentIndexCount,
        uint index)
    {
        indicesSpan[currentIndexCount++] = index;
        indicesSpan[currentIndexCount++] = index + 1;
        indicesSpan[currentIndexCount++] = index + 2;
        indicesSpan[currentIndexCount++] = index;
        indicesSpan[currentIndexCount++] = index + 2;
        indicesSpan[currentIndexCount++] = index + 3;
    }

    private static void AppendAffineStrokeSegmentCapTriangles(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        PenLineCap lineCap,
        float penBrushIdx,
        float localThickness,
        Vector2 localCenter,
        Vector2 localDirectionAlongPath,
        Matrix4x4 transform,
        bool isEdgeAliased,
        bool isStart)
    {
        if (lineCap == PenLineCap.Round)
        {
            AppendAffineRoundStrokeCapVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                localThickness,
                localCenter,
                localDirectionAlongPath,
                transform,
                isEdgeAliased,
                isStart);
            return;
        }
        var directionLength = localDirectionAlongPath.Length();
        if (!float.IsFinite(directionLength) || directionLength <= StrokeEpsilon)
        {
            return;
        }

        Span<StrokeJoinTriangle> localTriangles =
            stackalloc StrokeJoinTriangle[StrokeCapGeometry.MaxTrianglesPerCap];
        Vector2 lineStart = isStart
            ? localCenter
            : localCenter - localDirectionAlongPath;
        Vector2 lineEnd = isStart
            ? localCenter + localDirectionAlongPath
            : localCenter;
        int localTriangleCount = StrokeCapGeometry.WriteLineCap(
            localTriangles,
            lineCap,
            localThickness,
            lineStart,
            lineEnd,
            isStart);
        var generatedTriangles = localTriangles[..localTriangleCount];
        for (var triangleIndex = 0; triangleIndex < generatedTriangles.Length; triangleIndex++)
        {
            var localTriangle = generatedTriangles[triangleIndex];
            var transformedTriangle = new StrokeJoinTriangle(
                Vector2.Transform(localTriangle.P0, transform),
                Vector2.Transform(localTriangle.P1, transform),
                Vector2.Transform(localTriangle.P2, transform));
            var edgeMasks = GetStrokeCapTopologyEdgeMasks(
                lineCap,
                generatedTriangles.Length,
                triangleIndex);
            AppendStrokeTriangleVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                transformedTriangle,
                edgeMasks.Exterior,
                edgeMasks.OwnedInternal,
                isEdgeAliased);
        }
    }

    private static void AppendStrokeSegmentJoinTriangles(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        Pen pen,
        float thickness,
        Vector4 penSolidColor,
        float penBrushIdx,
        Vector2 joinPoint,
        Vector2 incomingDirection,
        Vector2 outgoingDirection,
        bool isEdgeAliased,
        bool isSmoothJoin)
    {
        Span<StrokeJoinTriangle> triangles =
            stackalloc StrokeJoinTriangle[StrokeJoinGeometry.MaxTrianglesPerJoin];
        int triangleCount = pen.UseWpfJoinSemantics
            ? StrokeJoinGeometry.WriteDirectionalJoin(triangles, pen, thickness,
                joinPoint, incomingDirection, outgoingDirection, isSmoothJoin)
            : StrokeJoinGeometry.WriteLineJoin(triangles, pen, thickness,
                joinPoint - incomingDirection, joinPoint, joinPoint + outgoingDirection, isSmoothJoin);

        var generatedTriangles = triangles[..triangleCount];
        for (var triangleIndex = 0; triangleIndex < generatedTriangles.Length; triangleIndex++)
        {
            var edgeMasks = GetStrokeJoinTopologyEdgeMasks(
                pen.UseWpfJoinSemantics && isSmoothJoin ? PenLineJoin.Round : pen.LineJoin,
                generatedTriangles.Length,
                triangleIndex);
            AppendStrokeTriangleVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                generatedTriangles[triangleIndex],
                edgeMasks.Exterior,
                edgeMasks.OwnedInternal,
                isEdgeAliased);
        }
    }

    private static void AppendStrokeSegmentCapTriangles(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        Pen pen,
        float thickness,
        Vector4 penSolidColor,
        float penBrushIdx,
        Vector2 center,
        Vector2 directionAlongPath,
        bool isEdgeAliased,
        bool isStart)
    {
        AppendStrokeSegmentCapTriangles(
            verticesSpan,
            indicesSpan,
            ref currentVertexCount,
            ref currentIndexCount,
            isStart ? pen.StartLineCap : pen.EndLineCap,
            thickness,
            penSolidColor,
            penBrushIdx,
            center,
            directionAlongPath,
            isEdgeAliased,
            isStart);
    }

    private static void AppendStrokeSegmentCapTriangles(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        PenLineCap lineCap,
        float thickness,
        Vector4 penSolidColor,
        float penBrushIdx,
        Vector2 center,
        Vector2 directionAlongPath,
        bool isEdgeAliased,
        bool isStart)
    {
        if (lineCap == PenLineCap.Round)
        {
            AppendAffineRoundStrokeCapVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                thickness,
                center,
                directionAlongPath,
                Matrix4x4.Identity,
                isEdgeAliased,
                isStart);
            return;
        }
        Span<StrokeJoinTriangle> triangles =
            stackalloc StrokeJoinTriangle[StrokeCapGeometry.MaxTrianglesPerCap];
        Vector2 lineStart = isStart
            ? center
            : center - directionAlongPath;
        Vector2 lineEnd = isStart
            ? center + directionAlongPath
            : center;
        int triangleCount = StrokeCapGeometry.WriteLineCap(
            triangles,
            lineCap,
            thickness,
            lineStart,
            lineEnd,
            isStart);
        var generatedTriangles = triangles[..triangleCount];
        for (var triangleIndex = 0; triangleIndex < generatedTriangles.Length; triangleIndex++)
        {
            var edgeMasks = GetStrokeCapTopologyEdgeMasks(
                lineCap,
                generatedTriangles.Length,
                triangleIndex);
            AppendStrokeTriangleVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                generatedTriangles[triangleIndex],
                edgeMasks.Exterior,
                edgeMasks.OwnedInternal,
                isEdgeAliased);
        }
    }

    private static void AppendAffineRoundStrokeCapVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float penBrushIdx,
        float localThickness,
        Vector2 localCenter,
        Vector2 localDirectionAlongPath,
        Matrix4x4 transform,
        bool isEdgeAliased,
        bool isStart)
    {
        var directionLength = localDirectionAlongPath.Length();
        if (!float.IsFinite(directionLength) ||
            directionLength <= StrokeEpsilon ||
            !float.IsFinite(localThickness) ||
            localThickness <= StrokeEpsilon ||
            !TransformMetrics.TryGetStrokeScales(
                transform,
                out _,
                out var minimumScale))
        {
            return;
        }

        var direction = localDirectionAlongPath / directionLength;
        var outward = isStart ? -direction : direction;
        var normal = new Vector2(-outward.Y, outward.X);
        var radius = localThickness * 0.5f;
        var localPadding = 1.5f / minimumScale;
        var minimumX = -localPadding;
        var maximumX = radius + localPadding;
        var minimumY = -radius - localPadding;
        var maximumY = radius + localPadding;
        Span<Vector2> coordinates =
        [
            new(minimumX, minimumY),
            new(maximumX, minimumY),
            new(maximumX, maximumY),
            new(minimumX, maximumY)
        ];
        var index = (uint)currentVertexCount;
        var shapeType = EncodeShapeType(isEdgeAliased, AffineRoundCapShapeType);
        for (var coordinateIndex = 0; coordinateIndex < coordinates.Length; coordinateIndex++)
        {
            var coordinate = coordinates[coordinateIndex];
            var localPosition = localCenter +
                outward * coordinate.X +
                normal * coordinate.Y;
            verticesSpan[currentVertexCount++] = new VectorVertex(
                Vector2.Transform(localPosition, transform),
                Vector4.Zero,
                coordinate,
                penBrushIdx,
                new Vector2(localThickness, 0f),
                (float)PenLineCap.Round,
                0f,
                shapeType);
        }
        AppendHairlineAdornmentIndices(
            indicesSpan,
            ref currentIndexCount,
            index);
    }

    private static (uint Exterior, uint OwnedInternal) GetStrokeCapTopologyEdgeMasks(
        PenLineCap lineCap,
        int triangleCount,
        int triangleIndex)
    {
        if ((uint)triangleIndex >= (uint)triangleCount || triangleCount == 0)
        {
            return default;
        }
        if (lineCap == PenLineCap.Square && triangleCount == 2)
        {
            return triangleIndex == 0 ? (3u, 4u) : (2u, 0u);
        }
        if (lineCap == PenLineCap.Triangle && triangleCount == 1)
        {
            return (3u, 0u);
        }

        return (2u, triangleIndex + 1 < triangleCount ? 4u : 0u);
    }

    private static (uint Exterior, uint OwnedInternal) GetStrokeJoinTopologyEdgeMasks(
        PenLineJoin lineJoin,
        int triangleCount,
        int triangleIndex)
    {
        if ((uint)triangleIndex >= (uint)triangleCount || triangleCount == 0)
        {
            return default;
        }
        if (triangleCount == 1)
        {
            return (7u, 0u);
        }
        if ((lineJoin is PenLineJoin.Miter or PenLineJoin.MiterOrBevel) && triangleCount == 2)
        {
            return (3u, triangleIndex == 0 ? 4u : 0u);
        }

        // The clipped-miter three-triangle fan shares the round fan's ordering:
        // center, preceding outer point, following outer point. Own each fan
        // diagonal once, retaining the existing first/last radial-edge policy.
        uint exterior = 2u;
        if (triangleIndex == 0)
        {
            exterior |= 1u;
        }
        if (triangleIndex + 1 == triangleCount)
        {
            exterior |= 4u;
            return (exterior, 0u);
        }
        return (exterior, 4u);
    }

    private static void AppendStrokeTriangleVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        float penBrushIdx,
        StrokeJoinTriangle triangle,
        uint exteriorEdgeMask,
        uint ownedInternalEdgeMask,
        bool isEdgeAliased)
    {
        var edge0 = triangle.P1 - triangle.P0;
        var edge1 = triangle.P2 - triangle.P0;
        var area = edge0.X * edge1.Y - edge0.Y * edge1.X;
        if (!float.IsFinite(area) || MathF.Abs(area) <= StrokeEpsilon)
        {
            return;
        }

        const float padding = 1.5f;
        var min = Vector2.Min(triangle.P0, Vector2.Min(triangle.P1, triangle.P2)) - new Vector2(padding);
        var max = Vector2.Max(triangle.P0, Vector2.Max(triangle.P1, triangle.P2)) + new Vector2(padding);
        if (!IsFinite(min) || !IsFinite(max))
        {
            return;
        }

        var trianglePoints = new Vector4(triangle.P0.X, triangle.P0.Y, triangle.P1.X, triangle.P1.Y);
        var shapeType = EncodeShapeType(isEdgeAliased, TriangleSdfShapeType);
        var index = (uint)currentVertexCount;

        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(min.X, min.Y), trianglePoints, new Vector2(min.X, min.Y), penBrushIdx, triangle.P2, exteriorEdgeMask, ownedInternalEdgeMask, shapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(max.X, min.Y), trianglePoints, new Vector2(max.X, min.Y), penBrushIdx, triangle.P2, exteriorEdgeMask, ownedInternalEdgeMask, shapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(max.X, max.Y), trianglePoints, new Vector2(max.X, max.Y), penBrushIdx, triangle.P2, exteriorEdgeMask, ownedInternalEdgeMask, shapeType);
        verticesSpan[currentVertexCount++] = new VectorVertex(
            new Vector2(min.X, max.Y), trianglePoints, new Vector2(min.X, max.Y), penBrushIdx, triangle.P2, exteriorEdgeMask, ownedInternalEdgeMask, shapeType);

        indicesSpan[currentIndexCount++] = index;
        indicesSpan[currentIndexCount++] = index + 1;
        indicesSpan[currentIndexCount++] = index + 2;
        indicesSpan[currentIndexCount++] = index;
        indicesSpan[currentIndexCount++] = index + 2;
        indicesSpan[currentIndexCount++] = index + 3;
    }

    private static void AppendDegenerateStrokeCapVertices(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        Pen pen,
        Vector4 penSolidColor,
        float penBrushIdx,
        float thickness,
        Vector2 localCenter,
        Matrix4x4 transform,
        bool isEdgeAliased)
    {
        if (pen.StartLineCap == PenLineCap.Flat && pen.EndLineCap == PenLineCap.Flat)
        {
            return;
        }

        if (pen.IsHairline || pen.IsFixed)
        {
            var encodedThickness = pen.IsHairline
                ? Pen.HairlineThickness
                : EncodeFixedDeviceStrokeThickness(thickness);
            if (pen.StartLineCap == pen.EndLineCap &&
                pen.StartLineCap is PenLineCap.Round or PenLineCap.Square)
            {
                AppendDeviceStrokeCapVertices(
                    verticesSpan,
                    indicesSpan,
                    ref currentVertexCount,
                    ref currentIndexCount,
                    penBrushIdx,
                    pen.StartLineCap,
                    localCenter,
                    Vector2.UnitX,
                    transform,
                    isEdgeAliased,
                    isStart: false,
                    isFullCap: true,
                    encodedThickness: encodedThickness);
                return;
            }

            AppendDeviceStrokeCapVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                pen.StartLineCap,
                localCenter,
                Vector2.UnitX,
                transform,
                isEdgeAliased,
                isStart: true,
                isFullCap: false,
                encodedThickness: encodedThickness);
            AppendDeviceStrokeCapVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penBrushIdx,
                pen.EndLineCap,
                localCenter,
                Vector2.UnitX,
                transform,
                isEdgeAliased,
                isStart: false,
                isFullCap: false,
                encodedThickness: encodedThickness);
            return;
        }

        if (pen.StartLineCap == pen.EndLineCap && pen.StartLineCap is PenLineCap.Round or PenLineCap.Square)
        {
            var strokeScale = TransformMetrics.GetStrokeScale(transform);
            var localThickness = float.IsFinite(strokeScale) && strokeScale > StrokeEpsilon
                ? thickness / strokeScale
                : thickness;
            var radius = localThickness * 0.5f;
            var padding = pen.StartLineCap == PenLineCap.Round && strokeScale > StrokeEpsilon
                ? 1.5f / strokeScale
                : 0f;
            var extent = radius + padding;
            var local0 = localCenter + new Vector2(-extent, -extent);
            var local1 = localCenter + new Vector2(extent, -extent);
            var local2 = localCenter + new Vector2(extent, extent);
            var local3 = localCenter + new Vector2(-extent, extent);
            var p0 = Vector2.Transform(local0, transform);
            var p1 = Vector2.Transform(local1, transform);
            var p2 = Vector2.Transform(local2, transform);
            var p3 = Vector2.Transform(local3, transform);

            var shapeType = EncodeShapeType(
                isEdgeAliased,
                pen.StartLineCap == PenLineCap.Round ? 1f : 7f);
            var shapeSize = new Vector2(radius * 2f, radius * 2f);
            var shapeColor = pen.Brush is SolidColorBrush
                ? penSolidColor
                : new Vector4(localCenter.X, localCenter.Y, 0f, 0f);
            var texCoord0 = pen.StartLineCap == PenLineCap.Round ? new Vector2(-extent, -extent) : local0;
            var texCoord1 = pen.StartLineCap == PenLineCap.Round ? new Vector2(extent, -extent) : local1;
            var texCoord2 = pen.StartLineCap == PenLineCap.Round ? new Vector2(extent, extent) : local2;
            var texCoord3 = pen.StartLineCap == PenLineCap.Round ? new Vector2(-extent, extent) : local3;
            var index = (uint)currentVertexCount;

            verticesSpan[currentVertexCount++] = new VectorVertex(p0, shapeColor, texCoord0, penBrushIdx, shapeSize: shapeSize, shapeType: shapeType);
            verticesSpan[currentVertexCount++] = new VectorVertex(p1, shapeColor, texCoord1, penBrushIdx, shapeSize: shapeSize, shapeType: shapeType);
            verticesSpan[currentVertexCount++] = new VectorVertex(p2, shapeColor, texCoord2, penBrushIdx, shapeSize: shapeSize, shapeType: shapeType);
            verticesSpan[currentVertexCount++] = new VectorVertex(p3, shapeColor, texCoord3, penBrushIdx, shapeSize: shapeSize, shapeType: shapeType);

            indicesSpan[currentIndexCount++] = index;
            indicesSpan[currentIndexCount++] = index + 1;
            indicesSpan[currentIndexCount++] = index + 2;
            indicesSpan[currentIndexCount++] = index;
            indicesSpan[currentIndexCount++] = index + 2;
            indicesSpan[currentIndexCount++] = index + 3;
            return;
        }

        var centerPoint = Vector2.Transform(localCenter, transform);
        var direction = TransformDirection(Vector2.UnitX, transform);
        if (direction.LengthSquared() <= StrokeEpsilon * StrokeEpsilon)
        {
            direction = Vector2.UnitX;
        }

        AppendStrokeSegmentCapTriangles(
            verticesSpan,
            indicesSpan,
            ref currentVertexCount,
            ref currentIndexCount,
            pen,
            thickness,
            penSolidColor,
            penBrushIdx,
            centerPoint,
            direction,
            isEdgeAliased,
            isStart: true);
        AppendStrokeSegmentCapTriangles(
            verticesSpan,
            indicesSpan,
            ref currentVertexCount,
            ref currentIndexCount,
            pen,
            thickness,
            penSolidColor,
            penBrushIdx,
            centerPoint,
            direction,
            isEdgeAliased,
            isStart: false);
    }

    internal static Vector2 TransformDirection(Vector2 direction, Matrix4x4 transform)
    {
        return Vector2.Transform(direction, transform) - Vector2.Transform(Vector2.Zero, transform);
    }

    internal static bool TryGetPathSegmentStartDirection(PathSegment segment, Vector2 segmentStart, out Vector2 direction)
    {
        switch (segment)
        {
            case LineSegment line:
                return TrySelectDirection(out direction, line.Point - segmentStart);
            case QuadraticBezierSegment quadratic:
                return TrySelectDirection(
                    out direction,
                    quadratic.ControlPoint - segmentStart,
                    quadratic.Point - segmentStart);
            case RationalQuadraticBezierSegment rationalQuadratic:
                return TrySelectDirection(
                    out direction,
                    rationalQuadratic.ControlPoint - segmentStart,
                    rationalQuadratic.Point - segmentStart);
            case RationalCubicBezierSegment rationalCubic:
                return TrySelectDirection(
                    out direction,
                    rationalCubic.ControlPoint1 - segmentStart,
                    rationalCubic.ControlPoint2 - segmentStart,
                    rationalCubic.Point - segmentStart);
            case CubicBezierSegment cubic:
                return TrySelectDirection(
                    out direction,
                    cubic.ControlPoint1 - segmentStart,
                    cubic.ControlPoint2 - segmentStart,
                    cubic.Point - segmentStart);
            case ArcSegment arc:
                return TryGetArcDirection(segmentStart, arc, isStart: true, out direction);
            default:
                direction = default;
                return false;
        }
    }

    internal static bool TryGetPathSegmentEndDirection(PathSegment segment, Vector2 segmentStart, out Vector2 direction)
    {
        switch (segment)
        {
            case LineSegment line:
                return TrySelectDirection(out direction, line.Point - segmentStart);
            case QuadraticBezierSegment quadratic:
                return TrySelectDirection(
                    out direction,
                    quadratic.Point - quadratic.ControlPoint,
                    quadratic.Point - segmentStart);
            case RationalQuadraticBezierSegment rationalQuadratic:
                return TrySelectDirection(
                    out direction,
                    rationalQuadratic.Point - rationalQuadratic.ControlPoint,
                    rationalQuadratic.Point - segmentStart);
            case RationalCubicBezierSegment rationalCubic:
                return TrySelectDirection(
                    out direction,
                    rationalCubic.Point - rationalCubic.ControlPoint2,
                    rationalCubic.Point - rationalCubic.ControlPoint1,
                    rationalCubic.Point - segmentStart);
            case CubicBezierSegment cubic:
                return TrySelectDirection(
                    out direction,
                    cubic.Point - cubic.ControlPoint2,
                    cubic.Point - cubic.ControlPoint1,
                    cubic.Point - segmentStart);
            case ArcSegment arc:
                return TryGetArcDirection(segmentStart, arc, isStart: false, out direction);
            default:
                direction = default;
                return false;
        }
    }

    private static bool TryGetArcDirection(Vector2 segmentStart, ArcSegment arc, bool isStart, out Vector2 direction)
    {
        direction = default;
        if (!ArcSegmentGeometry.TryGetArcCenter(
                segmentStart,
                arc.Point,
                arc.Size,
                arc.RotationAngle,
                arc.IsLargeArc,
                arc.SweepDirection,
                out _,
                out float theta1,
                out float deltaTheta,
                out float radiusX,
                out float radiusY))
        {
            return false;
        }

        float phi = arc.RotationAngle * MathF.PI / 180f;
        float cosPhi = MathF.Cos(phi);
        float sinPhi = MathF.Sin(phi);
        var axisX = new Vector2(radiusX * cosPhi, radiusX * sinPhi);
        var axisY = new Vector2(-radiusY * sinPhi, radiusY * cosPhi);
        float theta = isStart ? theta1 : theta1 + deltaTheta;
        float sweepSign = deltaTheta < 0f ? -1f : 1f;
        var tangent = (-axisX * MathF.Sin(theta) + axisY * MathF.Cos(theta)) * sweepSign;

        return TrySelectDirection(out direction, tangent);
    }

    private static bool TrySelectDirection(out Vector2 direction, Vector2 candidate)
    {
        if (TryUseDirection(candidate, out direction))
        {
            return true;
        }

        direction = default;
        return false;
    }

    private static bool TrySelectDirection(
        out Vector2 direction,
        Vector2 first,
        Vector2 second)
    {
        if (TryUseDirection(first, out direction) ||
            TryUseDirection(second, out direction))
        {
            return true;
        }

        direction = default;
        return false;
    }

    private static bool TrySelectDirection(
        out Vector2 direction,
        Vector2 first,
        Vector2 second,
        Vector2 third)
    {
        if (TryUseDirection(first, out direction) ||
            TryUseDirection(second, out direction) ||
            TryUseDirection(third, out direction))
        {
            return true;
        }

        direction = default;
        return false;
    }

    private static bool TryUseDirection(Vector2 candidate, out Vector2 direction)
    {
        var length = candidate.Length();
        if (float.IsFinite(length) && length > StrokeEpsilon)
        {
            direction = candidate;
            return true;
        }

        direction = default;
        return false;
    }

    private static bool IsFinite(Vector2 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y);
    }

    internal static bool TryGetPathSegmentEndPoint(PathSegment segment, out Vector2 endPoint)
    {
        switch (segment)
        {
            case LineSegment line:
                endPoint = line.Point;
                return true;
            case QuadraticBezierSegment quadratic:
                endPoint = quadratic.Point;
                return true;
            case RationalQuadraticBezierSegment rationalQuadratic:
                endPoint = rationalQuadratic.Point;
                return true;
            case RationalCubicBezierSegment rationalCubic:
                endPoint = rationalCubic.Point;
                return true;
            case CubicBezierSegment cubic:
                endPoint = cubic.Point;
                return true;
            case ArcSegment arc:
                endPoint = arc.Point;
                return true;
            default:
                endPoint = default;
                return false;
        }
    }

    private void CompileHatchCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        SwitchBatch(BatchType.Vector);
        var pipeline = GetExtension(CompositorBuiltInExtensions.Hatch);
        if (pipeline != null)
        {
            var localCmd = cmd;
            pipeline.Compile(this, null, transform, ref localCmd);
        }
    }

    private void CompileAcisCommand(IRenderDataProvider? provider, RenderCommand cmd, Matrix4x4 transform)
    {
        SwitchBatch(BatchType.Vector);
        var pipeline = GetExtension(CompositorBuiltInExtensions.AcisSolid);
        if (pipeline != null)
        {
            var localCmd = cmd;
            pipeline.Compile(this, provider, transform, ref localCmd);
        }
    }

    /// <summary>
    /// Resolves the local and device-space widths for a retained stroke without allocating.
    /// </summary>
    /// <remarks>
    /// New commands retain their source-space width and set <see cref="RenderCommand.IsPenThicknessLocal"/>.
    /// Older bridge commands may store a width pre-scaled by <see cref="RenderCommand.Transform"/>;
    /// dividing by that command scale recovers the source width before the complete visual transform is
    /// applied. A conformal transform can use the scalar device width directly. A non-conformal affine
    /// transform must instead expand the source outline and transform that geometry, preserving directional
    /// width under anisotropic scale and shear.
    /// </remarks>
    private static StrokeCompileState ResolveStrokeCompileState(
        in RenderCommand cmd,
        Matrix4x4 fullTransform)
    {
        if (!IsFiniteInvertibleAffine2D(fullTransform) ||
            !TryResolveLocalStrokeThickness(cmd, out var localThickness) ||
            !TransformMetrics.TryGetStrokeScales(
                fullTransform,
                out var maximumScale,
                out var minimumScale))
        {
            return default;
        }

        var isHairline = cmd.Pen!.IsHairline;
        if (isHairline)
        {
            // The retained sentinel means "one framebuffer pixel", not zero
            // local units. Centerline geometry is transformed normally while
            // direct stroke expansion remains in device space. Separate
            // conservative local widths keep CPU-generated caps/joins and SDF
            // raster bounds valid without changing dash distances (basis 1).
            return new StrokeCompileState(
                localThickness,
                1f / maximumScale,
                1f / minimumScale,
                1f,
                RequiresAffineGeometry: false,
                IsHairline: true,
                IsFixedDevice: false);
        }

        if (cmd.Pen.IsFixed)
        {
            // Fixed positive strokes transform their centerline first and
            // expand the requested width in device space. Conservative local
            // bounds use sigma_min so late downscales cannot clip the stroke.
            return new StrokeCompileState(
                localThickness,
                localThickness / maximumScale,
                localThickness / minimumScale,
                localThickness,
                RequiresAffineGeometry: false,
                IsHairline: false,
                IsFixedDevice: true);
        }

        return new StrokeCompileState(
            localThickness,
            localThickness,
            localThickness,
            localThickness * maximumScale,
            RequiresAffineStrokeGeometry(fullTransform),
            IsHairline: false,
            IsFixedDevice: false);
    }

    internal static bool IsRenderableStroke(Pen? pen)
    {
        pen?.ValidateJoinSemantics();
        return pen != null &&
            float.IsFinite(pen.Thickness) &&
            (pen.IsHairline || pen.Thickness > 0f);
    }

    internal static bool TryResolveLocalStrokeThickness(
        in RenderCommand cmd,
        out float localThickness)
    {
        var pen = cmd.Pen;
        if (!IsRenderableStroke(pen))
        {
            localThickness = 0f;
            return false;
        }

        if (pen!.IsHairline)
        {
            // Dash values on a Skia hairline use the documented logical
            // one-unit basis. The sentinel itself remains on the Pen so
            // compilation and replay can still distinguish device hairlines
            // from ordinary one-unit strokes.
            localThickness = 1f;
            return true;
        }

        localThickness = pen.Thickness;
        if (!cmd.IsPenThicknessLocal && cmd.Transform != default)
        {
            if (!IsFiniteInvertibleAffine2D(cmd.Transform) ||
                !TransformMetrics.TryGetStrokeScale(cmd.Transform, out var recordedScale))
            {
                localThickness = 0f;
                return false;
            }
            localThickness /= recordedScale;
        }

        return float.IsFinite(localThickness) && localThickness > 0f;
    }

    private void CompileDashedStrokePath(
        in RenderCommand cmd,
        PathGeometry sourcePath,
        in StrokeCompileState stroke,
        Matrix4x4 transform)
    {
        if (TryPrepareLinearDashCommand(cmd, sourcePath, stroke.LocalThickness, out var preparedCommand))
        {
            CompilePathCommand(preparedCommand, transform);
            return;
        }
        var pen = cmd.Pen!;
        PathGeometry dashedPath;
        Pen undashedPen;
        if (cmd.GeometryCache?.TryGetDashedStrokePath(
                pen,
                stroke.LocalThickness,
                out dashedPath,
                out undashedPen) != true)
        {
            if (!TryCreateDashedStrokePath(
                    sourcePath,
                    pen,
                    stroke.LocalThickness,
                    out dashedPath))
            {
                throw new NotSupportedException(
                    "Dashed strokes are not supported for this geometry.");
            }

            undashedPen = CreateUndashedPen(pen, stroke.LocalThickness);
        }

        var pathCommand = cmd;
        pathCommand.Type = RenderCommandType.DrawPath;
        pathCommand.Path = dashedPath;
        pathCommand.Brush = null;
        pathCommand.Pen = undashedPen;
        pathCommand.Transform = default;
        pathCommand.IsPenThicknessLocal = true;
        CompilePathCommand(pathCommand, transform);
    }

    internal static bool TryPrepareLinearDashCommand(in RenderCommand source, PathGeometry path,
        float localThickness, out RenderCommand prepared)
    {
        prepared = default;
        var pen = source.Pen!;
        if (!RenderCommandGeometryCache.IsLinearDashCandidate(pen)) return false;
        var cache = source.GeometryCache is { } existing && ReferenceEquals(existing.StrokePath, path)
            ? existing : RenderCommandGeometryCache.ForStrokePath(path);
        if (!cache.SupportsLinearDashCoverage(pen)) return false;
        if (!cache.TryGetLinearDashCoverage(pen, localThickness, out var coverage))
            throw new NotSupportedException("The linear dashed stroke cannot be prepared without losing coverage.");
        prepared = source;
        prepared.Type = RenderCommandType.DrawPath;
        prepared.Path = coverage.Path;
        prepared.Brush = coverage.Pen == null ? pen.Brush : null;
        prepared.Pen = coverage.Pen;
        prepared.GeometryCache = coverage.GeometryCache;
        prepared.Transform = default;
        prepared.IsPenThicknessLocal = coverage.Pen != null;
        return true;
    }

    private void CompileRetainedStrokePath(
        in RenderCommand cmd,
        PathGeometry sourcePath,
        in StrokeCompileState stroke,
        Matrix4x4 transform)
    {
        if (cmd.Pen!.HasDashPattern)
        {
            CompileDashedStrokePath(cmd, sourcePath, stroke, transform);
            return;
        }

        var pathCommand = cmd;
        pathCommand.Type = RenderCommandType.DrawPath;
        pathCommand.Path = sourcePath;
        pathCommand.Brush = null;
        pathCommand.Transform = default;
        pathCommand.IsPenThicknessLocal = true;

        // Current recorders already retain source-space thickness, so the common
        // path preserves pen identity. Only legacy pre-scaled commands need a
        // one-time compatibility pen carrying the recovered local width.
        if (!cmd.IsPenThicknessLocal && !cmd.Pen.IsHairline)
        {
            pathCommand.Pen = CreatePenWithThickness(
                cmd.Pen,
                stroke.RetainedThickness);
        }

        CompilePathCommand(pathCommand, transform);
    }

    private static bool RequiresEndpointCapGeometry(Pen pen) =>
        pen.StartLineCap != PenLineCap.Flat ||
        pen.EndLineCap != PenLineCap.Flat;

    private void CompileLineCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        SwitchBatch(BatchType.Vector);
        if (!IsRenderableStroke(cmd.Pen)) return;
        var stroke = ResolveStrokeCompileState(cmd, transform);
        if (!stroke.IsValid) return;
        if (cmd.Pen!.HasDashPattern || RequiresEndpointCapGeometry(cmd.Pen))
        {
            var path = cmd.GeometryCache?.StrokePath ??
                RenderCommandGeometryCache.CreateLinePath(cmd.Position, cmd.Position2);
            CompileRetainedStrokePath(cmd, path, stroke, transform);
            return;
        }

        int startIndex = _vectorVerticesList.Count;
        float penBrushIdx = RegisterBrush(cmd.Pen.Brush);
        var penSolidColor = (cmd.Pen.Brush is SolidColorBrush solid) ? solid.Color : new Vector4(1f, 1f, 1f, 1f);

        if (stroke.RequiresAffineGeometry)
        {
            var vertexStart = _vectorVerticesList.Count;
            var indexStart = _vectorIndicesList.Count;
            CollectionsMarshal.SetCount(_vectorVerticesList, vertexStart + 4);
            CollectionsMarshal.SetCount(_vectorIndicesList, indexStart + 6);
            var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
            var indices = CollectionsMarshal.AsSpan(_vectorIndicesList);
            var vertexCount = vertexStart;
            var indexCount = indexStart;
            AppendAffineStrokeLineVertices(
                vertices,
                indices,
                ref vertexCount,
                ref indexCount,
                penSolidColor,
                penBrushIdx,
                stroke.LocalGeometryThickness,
                cmd.Position,
                cmd.Position2,
                transform,
                cmd.IsEdgeAliased);
            CollectionsMarshal.SetCount(_vectorVerticesList, vertexCount);
            CollectionsMarshal.SetCount(_vectorIndicesList, indexCount);
            ClampVectorVerticesToActiveClip(startIndex);
            return;
        }

        var p0_pos = Vector2.Transform(cmd.Position, transform);
        var p1_pos = Vector2.Transform(cmd.Position2, transform);
        float thickness = stroke.EncodedThickness;
        var lineShapeType = EncodeShapeType(cmd, 3f);

        uint idxStart = (uint)startIndex;

        int originalVertexCount = _vectorVerticesList.Count;
        CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + 4);
        var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, 4);

        vertexSpan[0] = new VectorVertex(p0_pos, penSolidColor, p0_pos, penBrushIdx, p1_pos, 1f, thickness, lineShapeType);
        vertexSpan[1] = new VectorVertex(p0_pos, penSolidColor, p0_pos, penBrushIdx, p1_pos, -1f, thickness, lineShapeType);
        vertexSpan[2] = new VectorVertex(p1_pos, penSolidColor, p0_pos, penBrushIdx, p1_pos, 2f, thickness, lineShapeType);
        vertexSpan[3] = new VectorVertex(p1_pos, penSolidColor, p0_pos, penBrushIdx, p1_pos, -2f, thickness, lineShapeType);

        int originalIndexCount = _vectorIndicesList.Count;
        CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + 6);
        var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, 6);

        indexSpan[0] = idxStart;
        indexSpan[1] = idxStart + 1;
        indexSpan[2] = idxStart + 2;
        indexSpan[3] = idxStart + 1;
        indexSpan[4] = idxStart + 3;
        indexSpan[5] = idxStart + 2;

        ClampVectorVerticesToActiveClip(startIndex);
    }

    private void CompileLine3DCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        SwitchBatch(BatchType.Vector);
        var pipeline = GetExtension(CompositorBuiltInExtensions.Line3D);
        if (pipeline != null)
        {
            var localCmd = cmd;
            pipeline.Compile(this, null, transform, ref localCmd);
        }
    }

    private void CompileBezierCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        SwitchBatch(BatchType.Vector);
        if (!IsRenderableStroke(cmd.Pen)) return;
        var stroke = ResolveStrokeCompileState(cmd, transform);
        if (!stroke.IsValid) return;
        if (cmd.Pen!.HasDashPattern || RequiresEndpointCapGeometry(cmd.Pen))
        {
            var path = cmd.GeometryCache?.StrokePath ??
                RenderCommandGeometryCache.CreateQuadraticBezierPath(
                    cmd.Position,
                    cmd.Position2,
                    cmd.Position3);
            CompileRetainedStrokePath(cmd, path, stroke, transform);
            return;
        }
        int startIndex = _vectorVerticesList.Count;
        float penBrushIdx = RegisterBrush(cmd.Pen.Brush);
        var penSolidColor = (cmd.Pen.Brush is SolidColorBrush solid) ? solid.Color : new Vector4(1f, 1f, 1f, 1f);
        float thickness = stroke.EncodedThickness;

        if (stroke.RequiresAffineGeometry)
        {
            int affineSegmentCount = GetAffineQuadraticSegmentCount(
                cmd.Position,
                cmd.Position2,
                cmd.Position3,
                transform);
            var vertexStart = _vectorVerticesList.Count;
            var indexStart = _vectorIndicesList.Count;
            CollectionsMarshal.SetCount(_vectorVerticesList, vertexStart + (4 * affineSegmentCount));
            CollectionsMarshal.SetCount(_vectorIndicesList, indexStart + (6 * affineSegmentCount));
            var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
            var indices = CollectionsMarshal.AsSpan(_vectorIndicesList);
            var vertexCount = vertexStart;
            var indexCount = indexStart;
            AppendAffineStrokeQuadraticVertices(
                vertices,
                indices,
                ref vertexCount,
                ref indexCount,
                penBrushIdx,
                stroke.LocalGeometryThickness,
                cmd.Position,
                cmd.Position2,
                cmd.Position3,
                transform,
                cmd.IsEdgeAliased,
                affineSegmentCount);
            CollectionsMarshal.SetCount(_vectorVerticesList, vertexCount);
            CollectionsMarshal.SetCount(_vectorIndicesList, indexCount);
            ClampVectorVerticesToActiveClip(startIndex);
            return;
        }

        var p0_trans = Vector2.Transform(cmd.Position, transform);
        var p1_trans = Vector2.Transform(cmd.Position2, transform);
        var p2_trans = Vector2.Transform(cmd.Position3, transform);

        const int N = 24;
        uint idxStart = (uint)startIndex;

        var baseVertex = new VectorVertex(p0_trans, Vector4.Zero, p1_trans, penBrushIdx, p2_trans, idxStart, thickness, EncodeShapeType(cmd, 5f));

        int originalVertexCount = _vectorVerticesList.Count;
        int vertexToAdd = 2 * (N + 1);
        CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + vertexToAdd);
        var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, vertexToAdd);
        vertexSpan.Fill(baseVertex);

        int originalIndexCount = _vectorIndicesList.Count;
        int indicesToAdd = 6 * N;
        CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + indicesToAdd);
        var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, indicesToAdd);

        for (int i = 0; i < N; i++)
        {
            uint currentLeft = (uint)(idxStart + 2 * i);
            uint currentRight = (uint)(idxStart + 2 * i + 1);
            uint nextLeft = (uint)(idxStart + 2 * i + 2);
            uint nextRight = (uint)(idxStart + 2 * i + 3);

            int baseIdx = 6 * i;
            indexSpan[baseIdx] = currentLeft;
            indexSpan[baseIdx + 1] = currentRight;
            indexSpan[baseIdx + 2] = nextLeft;
            indexSpan[baseIdx + 3] = currentRight;
            indexSpan[baseIdx + 4] = nextRight;
            indexSpan[baseIdx + 5] = nextLeft;
        }

        ClampVectorVerticesToActiveClip(startIndex);
    }

    private void CompileCubicBezierCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        SwitchBatch(BatchType.Vector);
        if (!IsRenderableStroke(cmd.Pen)) return;
        var stroke = ResolveStrokeCompileState(cmd, transform);
        if (!stroke.IsValid) return;
        if (cmd.Pen!.HasDashPattern || RequiresEndpointCapGeometry(cmd.Pen))
        {
            var path = cmd.GeometryCache?.StrokePath ??
                RenderCommandGeometryCache.CreateCubicBezierPath(
                    cmd.Position,
                    cmd.Position2,
                    cmd.Position3,
                    cmd.Position4);
            CompileRetainedStrokePath(cmd, path, stroke, transform);
            return;
        }
        int startIndex = _vectorVerticesList.Count;
        float penBrushIdx = RegisterBrush(cmd.Pen.Brush);
        var penSolidColor = (cmd.Pen.Brush is SolidColorBrush solid) ? solid.Color : new Vector4(1f, 1f, 1f, 1f);
        float thickness = stroke.EncodedThickness;

        if (stroke.RequiresAffineGeometry)
        {
            int affineSegmentCount = GetAffineCubicSegmentCount(
                cmd.Position,
                cmd.Position2,
                cmd.Position3,
                cmd.Position4,
                transform);
            var vertexStart = _vectorVerticesList.Count;
            var indexStart = _vectorIndicesList.Count;
            CollectionsMarshal.SetCount(_vectorVerticesList, vertexStart + (4 * affineSegmentCount));
            CollectionsMarshal.SetCount(_vectorIndicesList, indexStart + (6 * affineSegmentCount));
            var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
            var indices = CollectionsMarshal.AsSpan(_vectorIndicesList);
            var vertexCount = vertexStart;
            var indexCount = indexStart;
            AppendAffineStrokeCubicVertices(
                vertices,
                indices,
                ref vertexCount,
                ref indexCount,
                penBrushIdx,
                stroke.LocalGeometryThickness,
                cmd.Position,
                cmd.Position2,
                cmd.Position3,
                cmd.Position4,
                transform,
                cmd.IsEdgeAliased,
                affineSegmentCount);
            CollectionsMarshal.SetCount(_vectorVerticesList, vertexCount);
            CollectionsMarshal.SetCount(_vectorIndicesList, indexCount);
            ClampVectorVerticesToActiveClip(startIndex);
            return;
        }

        var p0_trans = Vector2.Transform(cmd.Position, transform);
        var p1_trans = Vector2.Transform(cmd.Position2, transform);
        var p2_trans = Vector2.Transform(cmd.Position3, transform);
        var p3_trans = Vector2.Transform(cmd.Position4, transform);

        const int N = 24;
        uint idxStart = (uint)startIndex;

        var baseVertex = new VectorVertex(p0_trans, new Vector4(p3_trans.X, p3_trans.Y, 0f, 0f), p1_trans, penBrushIdx, p2_trans, idxStart, thickness, EncodeShapeType(cmd, 6f));

        int originalVertexCount = _vectorVerticesList.Count;
        int vertexToAdd = 2 * (N + 1);
        CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + vertexToAdd);
        var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, vertexToAdd);
        vertexSpan.Fill(baseVertex);

        int originalIndexCount = _vectorIndicesList.Count;
        int indicesToAdd = 6 * N;
        CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + indicesToAdd);
        var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, indicesToAdd);

        for (int i = 0; i < N; i++)
        {
            uint currentLeft = (uint)(idxStart + 2 * i);
            uint currentRight = (uint)(idxStart + 2 * i + 1);
            uint nextLeft = (uint)(idxStart + 2 * i + 2);
            uint nextRight = (uint)(idxStart + 2 * i + 3);

            int baseIdx = 6 * i;
            indexSpan[baseIdx] = currentLeft;
            indexSpan[baseIdx + 1] = currentRight;
            indexSpan[baseIdx + 2] = nextLeft;
            indexSpan[baseIdx + 3] = currentRight;
            indexSpan[baseIdx + 4] = nextRight;
            indexSpan[baseIdx + 5] = nextLeft;
        }

        ClampVectorVerticesToActiveClip(startIndex);
    }

    private void CompilePolylineCommand(IRenderDataProvider? provider, RenderCommand cmd, Matrix4x4 transform)
    {
        ReadOnlySpan<Vector2> pointsSpan = cmd.PolylinePoints is { Length: > 0 } inlinePoints
            ? inlinePoints
            : provider != null && cmd.PointBufferCount > 0
                ? provider.GetPoints(cmd.PointBufferOffset, cmd.PointBufferCount)
                : ReadOnlySpan<Vector2>.Empty;

        CompilePolylinePoints(pointsSpan, cmd, transform);
    }

    private void CompilePolylinePoints(
        ReadOnlySpan<Vector2> pointsSpan,
        RenderCommand cmd,
        Matrix4x4 transform)
    {
        SwitchBatch(BatchType.Vector);
        if (!IsRenderableStroke(cmd.Pen)) return;
        var stroke = ResolveStrokeCompileState(cmd, transform);
        if (!stroke.IsValid) return;

        int count = pointsSpan.Length;
        if (count < 2) return;

        if (cmd.Pen!.HasDashPattern)
        {
            var path = cmd.GeometryCache?.GetOrCreatePolylineStrokePath(
                    pointsSpan,
                    cmd.IsClosed) ??
                RenderCommandGeometryCache.CreatePolylinePath(pointsSpan, cmd.IsClosed);
            CompileRetainedStrokePath(cmd, path, stroke, transform);
            return;
        }

        int startIndex = _vectorVerticesList.Count;
        float penBrushIdx = RegisterBrush(cmd.Pen.Brush);
        var penSolidColor = (cmd.Pen.Brush is SolidColorBrush solid) ? solid.Color : new Vector4(1f, 1f, 1f, 1f);
        float thickness = stroke.EncodedThickness;
        bool useAffineStrokeGeometry = stroke.RequiresAffineGeometry;
        int segmentBudget = cmd.IsClosed ? count : count - 1;
        int joinBudget = cmd.IsClosed ? count : Math.Max(0, count - 2);
        int capBudget = cmd.IsClosed ? 0 : 2;
        int maxAdornmentTriangles = checked(
            joinBudget * StrokeJoinGeometry.MaxTrianglesPerJoin +
            capBudget * StrokeCapGeometry.MaxTrianglesPerCap);
        int maxVertices = checked(segmentBudget * 4 + maxAdornmentTriangles * 4);
        int maxIndices = checked(segmentBudget * 6 + maxAdornmentTriangles * 6);

        int vertexStart = _vectorVerticesList.Count;
        int indexStart = _vectorIndicesList.Count;
        CollectionsMarshal.SetCount(
            _vectorVerticesList,
            checked(vertexStart + maxVertices));
        CollectionsMarshal.SetCount(
            _vectorIndicesList,
            checked(indexStart + maxIndices));

        var verticesSpan = CollectionsMarshal.AsSpan(_vectorVerticesList);
        var indicesSpan = CollectionsMarshal.AsSpan(_vectorIndicesList);
        int currentVertexCount = vertexStart;
        int currentIndexCount = indexStart;
        var firstSegmentStartDirection = default(Vector2);
        var previousSegmentEndDirection = default(Vector2);
        var lastCapCenter = default(Vector2);
        var lastCapDirection = default(Vector2);
        var degenerateStrokeCenter = pointsSpan[0];
        bool hasFirstSegmentStartDirection = false;
        bool hasPreviousSegmentEndDirection = false;
        bool hasLastCapCandidate = false;
        bool hasDegenerateStrokeCandidate = false;
        bool isFirstSegment = true;

        for (int segmentIndex = 0; segmentIndex < count - 1; segmentIndex++)
        {
            var segmentStart = pointsSpan[segmentIndex];
            var segmentEnd = pointsSpan[segmentIndex + 1];
            var directionCandidate = segmentEnd - segmentStart;
            bool hasDirection = TrySelectDirection(
                out var direction,
                directionCandidate);
            if (!hasDirection)
            {
                if (Vector2.DistanceSquared(segmentStart, segmentEnd) <=
                    StrokeEpsilon * StrokeEpsilon)
                {
                    if (isFirstSegment)
                    {
                        hasDegenerateStrokeCandidate = true;
                        degenerateStrokeCenter = segmentEnd;
                    }

                    continue;
                }

                hasDegenerateStrokeCandidate = false;
                hasPreviousSegmentEndDirection = false;
                hasLastCapCandidate = false;
                isFirstSegment = false;
                continue;
            }

            hasDegenerateStrokeCandidate = false;
            if (isFirstSegment)
            {
                firstSegmentStartDirection = direction;
                hasFirstSegmentStartDirection = true;
                if (!cmd.IsClosed)
                {
                    AppendPathStrokeSegmentCapTriangles(
                        verticesSpan,
                        indicesSpan,
                        ref currentVertexCount,
                        ref currentIndexCount,
                        penSolidColor,
                        penBrushIdx,
                        stroke.LocalGeometryThickness,
                        segmentStart,
                        direction,
                        transform,
                        useAffineStrokeGeometry,
                        stroke.IsHairline,
                        stroke.IsFixedDevice,
                        stroke.DeviceThickness,
                        cmd.IsEdgeAliased,
                        isStart: true,
                        lineCap: cmd.Pen.StartLineCap);
                }
            }
            else if (hasPreviousSegmentEndDirection)
            {
                AppendPathStrokeSegmentJoinTriangles(
                    verticesSpan,
                    indicesSpan,
                    ref currentVertexCount,
                    ref currentIndexCount,
                    cmd.Pen,
                    penSolidColor,
                    penBrushIdx,
                    stroke.LocalGeometryThickness,
                    segmentStart,
                    previousSegmentEndDirection,
                    direction,
                    transform,
                    useAffineStrokeGeometry,
                    cmd.IsEdgeAliased,
                    isSmoothJoin: false);
            }

            AppendPolylineStrokeLine(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penSolidColor,
                penBrushIdx,
                thickness,
                stroke.LocalGeometryThickness,
                segmentStart,
                segmentEnd,
                transform,
                useAffineStrokeGeometry,
                cmd.IsEdgeAliased);

            previousSegmentEndDirection = direction;
            hasPreviousSegmentEndDirection = true;
            lastCapCenter = segmentEnd;
            lastCapDirection = direction;
            hasLastCapCandidate = true;
            isFirstSegment = false;
        }

        if (!cmd.IsClosed && hasLastCapCandidate)
        {
            AppendPathStrokeSegmentCapTriangles(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penSolidColor,
                penBrushIdx,
                stroke.LocalGeometryThickness,
                lastCapCenter,
                lastCapDirection,
                transform,
                useAffineStrokeGeometry,
                stroke.IsHairline,
                stroke.IsFixedDevice,
                stroke.DeviceThickness,
                cmd.IsEdgeAliased,
                isStart: false,
                lineCap: cmd.Pen.EndLineCap);
        }
        else if (!cmd.IsClosed && hasDegenerateStrokeCandidate)
        {
            AppendDegenerateStrokeCapVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                cmd.Pen,
                penSolidColor,
                penBrushIdx,
                stroke.DeviceThickness,
                degenerateStrokeCenter,
                transform,
                cmd.IsEdgeAliased);
        }
        else if (cmd.IsClosed && pointsSpan[^1] != pointsSpan[0])
        {
            var closeLineStart = pointsSpan[^1];
            var closeLineEnd = pointsSpan[0];
            var closeLineDirection = closeLineEnd - closeLineStart;
            if (hasPreviousSegmentEndDirection)
            {
                AppendPathStrokeSegmentJoinTriangles(
                    verticesSpan,
                    indicesSpan,
                    ref currentVertexCount,
                    ref currentIndexCount,
                    cmd.Pen,
                    penSolidColor,
                    penBrushIdx,
                    stroke.LocalGeometryThickness,
                    closeLineStart,
                    previousSegmentEndDirection,
                    closeLineDirection,
                    transform,
                    useAffineStrokeGeometry,
                    cmd.IsEdgeAliased,
                    isSmoothJoin: false);
            }

            AppendPolylineStrokeLine(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penSolidColor,
                penBrushIdx,
                thickness,
                stroke.LocalGeometryThickness,
                closeLineStart,
                closeLineEnd,
                transform,
                useAffineStrokeGeometry,
                cmd.IsEdgeAliased);

            if (hasFirstSegmentStartDirection)
            {
                AppendPathStrokeSegmentJoinTriangles(
                    verticesSpan,
                    indicesSpan,
                    ref currentVertexCount,
                    ref currentIndexCount,
                    cmd.Pen,
                    penSolidColor,
                    penBrushIdx,
                    stroke.LocalGeometryThickness,
                    closeLineEnd,
                    closeLineDirection,
                    firstSegmentStartDirection,
                    transform,
                    useAffineStrokeGeometry,
                    cmd.IsEdgeAliased,
                    isSmoothJoin: false);
            }
        }
        else if (cmd.IsClosed &&
                 hasPreviousSegmentEndDirection &&
                 hasFirstSegmentStartDirection)
        {
            AppendPathStrokeSegmentJoinTriangles(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                cmd.Pen,
                penSolidColor,
                penBrushIdx,
                stroke.LocalGeometryThickness,
                pointsSpan[0],
                previousSegmentEndDirection,
                firstSegmentStartDirection,
                transform,
                useAffineStrokeGeometry,
                cmd.IsEdgeAliased,
                isSmoothJoin: false);
        }

        CollectionsMarshal.SetCount(_vectorVerticesList, currentVertexCount);
        CollectionsMarshal.SetCount(_vectorIndicesList, currentIndexCount);
        ClampVectorVerticesToActiveClip(startIndex);
    }

    private static void AppendPolylineStrokeLine(
        Span<VectorVertex> verticesSpan,
        Span<uint> indicesSpan,
        ref int currentVertexCount,
        ref int currentIndexCount,
        Vector4 penSolidColor,
        float penBrushIdx,
        float thickness,
        float localThickness,
        Vector2 localStart,
        Vector2 localEnd,
        Matrix4x4 transform,
        bool useAffineStrokeGeometry,
        bool isEdgeAliased)
    {
        if (useAffineStrokeGeometry)
        {
            AppendAffineStrokeLineVertices(
                verticesSpan,
                indicesSpan,
                ref currentVertexCount,
                ref currentIndexCount,
                penSolidColor,
                penBrushIdx,
                localThickness,
                localStart,
                localEnd,
                transform,
                isEdgeAliased);
            return;
        }

        AppendStrokeLineVertices(
            verticesSpan,
            indicesSpan,
            ref currentVertexCount,
            ref currentIndexCount,
            penSolidColor,
            penBrushIdx,
            thickness,
            Vector2.Transform(localStart, transform),
            Vector2.Transform(localEnd, transform),
            isEdgeAliased);
    }

    private void CompileSplineCommand(IRenderDataProvider? provider, RenderCommand cmd, Matrix4x4 transform)
    {
        SwitchBatch(BatchType.Vector);
        var pipeline = GetExtension(CompositorBuiltInExtensions.Spline);
        if (pipeline != null)
        {
            var localCmd = cmd;
            pipeline.Compile(this, provider, transform, ref localCmd);
        }
    }

    private void CompileFillTriangleCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        SwitchBatch(BatchType.Vector);
        if (cmd.Brush == null) return;
        int startIndex = _vectorVerticesList.Count;
        float brushIdx = RegisterBrush(cmd.Brush);
        var brushColor = (cmd.Brush is SolidColorBrush solid) ? solid.Color : new Vector4(1f, 1f, 1f, 1f);

        var p1 = Vector2.Transform(cmd.Position, transform);
        var p2 = Vector2.Transform(cmd.Position2, transform);
        var p3 = Vector2.Transform(cmd.Position3, transform);
        var fillShapeType = EncodeShapeType(cmd, 7f);

        uint idxStart = (uint)startIndex;

        int originalVertexCount = _vectorVerticesList.Count;
        CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + 3);
        var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, 3);

        vertexSpan[0] = new VectorVertex(p1, brushColor, cmd.Position, brushIdx, default, 0f, 0f, fillShapeType);
        vertexSpan[1] = new VectorVertex(p2, brushColor, cmd.Position2, brushIdx, default, 0f, 0f, fillShapeType);
        vertexSpan[2] = new VectorVertex(p3, brushColor, cmd.Position3, brushIdx, default, 0f, 0f, fillShapeType);

        int originalIndexCount = _vectorIndicesList.Count;
        CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + 3);
        var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, 3);

        indexSpan[0] = idxStart;
        indexSpan[1] = idxStart + 1;
        indexSpan[2] = idxStart + 2;

        if (_activeClipRect.HasValue)
        {
            var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
            for (int i = startIndex; i < vertices.Length; i++)
            {
                var v = vertices[i];
                v.Position = ClampToClip(v.Position);
                vertices[i] = v;
            }
        }
    }

    private void CompileVertexMeshCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        if (cmd.Brush is null || cmd.VertexMesh is not { } mesh)
        {
            return;
        }

        var triangleCount = mesh.GetTriangleCount();
        if (triangleCount == 0)
        {
            return;
        }

        SwitchBatch(BatchType.Vector);
        var positions = mesh.PositionArray;
        var textureCoordinates = mesh.TextureCoordinateArray;
        var colors = mesh.ColorArray;
        // Vertex-color blend modes must see the retained brush before semantic
        // opacity. The shared mesh shader applies active opacity after the
        // selected blend mode, alongside any independent opacity mask.
        var brushIndex = RegisterBrush(cmd.Brush, 1f);
        var shapeType = EncodeShapeType(cmd, VertexMeshShapeType);
        var startVertex = _vectorVerticesList.Count;
        var originalVertexCount = _vectorVerticesList.Count;
        CollectionsMarshal.SetCount(_vectorVerticesList, checked(originalVertexCount + positions.Length));
        var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, positions.Length);

        for (var index = 0; index < positions.Length; index++)
        {
            var localPosition = positions[index];
            var color = colors.Length > 0 ? ConvertColorToWorkingSpace(colors[index]) : Vector4.One;
            color.X *= color.W;
            color.Y *= color.W;
            color.Z *= color.W;
            vertices[index] = new VectorVertex(
                Vector2.Transform(localPosition, transform),
                color,
                textureCoordinates.Length > 0 ? textureCoordinates[index] : localPosition,
                brushIndex,
                default,
                (float)cmd.VertexColorBlendMode,
                _activeOpacity,
                shapeType);
        }

        var originalIndexCount = _vectorIndicesList.Count;
        CollectionsMarshal.SetCount(_vectorIndicesList, checked(originalIndexCount + triangleCount * 3));
        var indices = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, triangleCount * 3);
        var baseVertex = checked((uint)startVertex);
        var writtenIndexCount = 0;
        for (var triangle = 0; triangle < triangleCount; triangle++)
        {
            mesh.GetTriangle(triangle, out var index0, out var index1, out var index2);
            if ((uint)index0 >= (uint)positions.Length ||
                (uint)index1 >= (uint)positions.Length ||
                (uint)index2 >= (uint)positions.Length)
            {
                continue;
            }

            var offset = writtenIndexCount;
            indices[offset] = checked(baseVertex + (uint)index0);
            indices[offset + 1] = checked(baseVertex + (uint)index1);
            indices[offset + 2] = checked(baseVertex + (uint)index2);
            writtenIndexCount += 3;
        }

        CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + writtenIndexCount);

        if (_activeClipRect.HasValue)
        {
            for (var index = 0; index < vertices.Length; index++)
            {
                var vertex = vertices[index];
                vertex.Position = ClampToClip(vertex.Position);
                vertices[index] = vertex;
            }
        }
    }

    private void CompilePointBatchCommand(
        IRenderDataProvider? provider,
        RenderCommand cmd,
        Matrix4x4 transform)
    {
        ReadOnlySpan<Vector2> points = cmd.PolylinePoints is { Length: > 0 } inlinePoints
            ? inlinePoints
            : provider is not null && cmd.PointBufferCount > 0
                ? provider.GetPoints(cmd.PointBufferOffset, cmd.PointBufferCount)
                : ReadOnlySpan<Vector2>.Empty;
        if (cmd.Brush is null || points.IsEmpty)
        {
            return;
        }

        SwitchBatch(BatchType.Vector);
        var isHairline = cmd.RadiusX <= 0f;
        var radius = isHairline ? 0.5f : cmd.RadiusX;
        var diameter = radius * 2f;
        var shapeSize = new Vector2(diameter, diameter);
        var padding = cmd.IsEdgeAliased ? 0f : 1.5f;
        var round = cmd.IntParam != 0;
        var shapeType = EncodeShapeType(
            cmd,
            isHairline
                ? round ? RoundPointHairlineShapeType : SquarePointHairlineShapeType
                : round ? 1f : 0f);
        var brushIndex = RegisterBrush(cmd.Brush);
        var isSolid = cmd.Brush is SolidColorBrush;
        var solidColor = isSolid ? ((SolidColorBrush)cmd.Brush).Color : default;
        var originalVertexCount = _vectorVerticesList.Count;
        var originalIndexCount = _vectorIndicesList.Count;
        CollectionsMarshal.SetCount(_vectorVerticesList, checked(originalVertexCount + points.Length * 4));
        CollectionsMarshal.SetCount(_vectorIndicesList, checked(originalIndexCount + points.Length * 6));
        var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, points.Length * 4);
        var indices = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, points.Length * 6);

        for (var pointIndex = 0; pointIndex < points.Length; pointIndex++)
        {
            var center = points[pointIndex];
            var extent = radius + padding;
            var color = isSolid ? solidColor : new Vector4(center.X, center.Y, 0f, 0f);
            var vertexOffset = pointIndex * 4;
            Vector2 position0;
            Vector2 position1;
            Vector2 position2;
            Vector2 position3;
            if (isHairline)
            {
                var transformedCenter = Vector2.Transform(center, transform);
                position0 = transformedCenter;
                position1 = transformedCenter;
                position2 = transformedCenter;
                position3 = transformedCenter;
            }
            else
            {
                position0 = Vector2.Transform(center + new Vector2(-extent, -extent), transform);
                position1 = Vector2.Transform(center + new Vector2(extent, -extent), transform);
                position2 = Vector2.Transform(center + new Vector2(extent, extent), transform);
                position3 = Vector2.Transform(center + new Vector2(-extent, extent), transform);
            }

            vertices[vertexOffset] = new VectorVertex(
                position0,
                color,
                new Vector2(-extent, -extent),
                brushIndex,
                shapeSize,
                0f,
                0f,
                shapeType);
            vertices[vertexOffset + 1] = new VectorVertex(
                position1,
                color,
                new Vector2(extent, -extent),
                brushIndex,
                shapeSize,
                0f,
                0f,
                shapeType);
            vertices[vertexOffset + 2] = new VectorVertex(
                position2,
                color,
                new Vector2(extent, extent),
                brushIndex,
                shapeSize,
                0f,
                0f,
                shapeType);
            vertices[vertexOffset + 3] = new VectorVertex(
                position3,
                color,
                new Vector2(-extent, extent),
                brushIndex,
                shapeSize,
                0f,
                0f,
                shapeType);

            var baseVertex = checked((uint)(originalVertexCount + vertexOffset));
            var indexOffset = pointIndex * 6;
            indices[indexOffset] = baseVertex;
            indices[indexOffset + 1] = baseVertex + 1;
            indices[indexOffset + 2] = baseVertex + 2;
            indices[indexOffset + 3] = baseVertex;
            indices[indexOffset + 4] = baseVertex + 2;
            indices[indexOffset + 5] = baseVertex + 3;
        }

        if (_activeClipRect.HasValue)
        {
            for (var index = 0; index < vertices.Length; index++)
            {
                var vertex = vertices[index];
                vertex.Position = ClampToClip(vertex.Position);
                vertices[index] = vertex;
            }
        }
    }

    private void CompileFillQuadCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        SwitchBatch(BatchType.Vector);
        if (cmd.Brush == null) return;
        int startIndex = _vectorVerticesList.Count;
        float brushIdx = RegisterBrush(cmd.Brush);
        var brushColor = (cmd.Brush is SolidColorBrush solid) ? solid.Color : new Vector4(1f, 1f, 1f, 1f);

        var p1 = Vector2.Transform(cmd.Position, transform);
        var p2 = Vector2.Transform(cmd.Position2, transform);
        var p3 = Vector2.Transform(cmd.Position3, transform);
        var p4 = Vector2.Transform(cmd.Position4, transform);
        var fillShapeType = EncodeShapeType(cmd, 7f);

        uint idxStart = (uint)startIndex;

        int originalVertexCount = _vectorVerticesList.Count;
        CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + 4);
        var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, 4);

        vertexSpan[0] = new VectorVertex(p1, brushColor, cmd.Position, brushIdx, default, 0f, 0f, fillShapeType);
        vertexSpan[1] = new VectorVertex(p2, brushColor, cmd.Position2, brushIdx, default, 0f, 0f, fillShapeType);
        vertexSpan[2] = new VectorVertex(p3, brushColor, cmd.Position3, brushIdx, default, 0f, 0f, fillShapeType);
        vertexSpan[3] = new VectorVertex(p4, brushColor, cmd.Position4, brushIdx, default, 0f, 0f, fillShapeType);

        int originalIndexCount = _vectorIndicesList.Count;
        CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + 6);
        var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, 6);

        indexSpan[0] = idxStart;
        indexSpan[1] = idxStart + 1;
        indexSpan[2] = idxStart + 2;
        indexSpan[3] = idxStart;
        indexSpan[4] = idxStart + 2;
        indexSpan[5] = idxStart + 3;

        if (_activeClipRect.HasValue)
        {
            var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
            for (int i = startIndex; i < vertices.Length; i++)
            {
                var v = vertices[i];
                v.Position = ClampToClip(v.Position);
                vertices[i] = v;
            }
        }
    }

    private void CompileDotGridCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        if (cmd.Brush == null || cmd.Rect.Width <= 0f || cmd.Rect.Height <= 0f ||
            cmd.RadiusX <= 0f || cmd.RadiusY <= 0f)
        {
            return;
        }

        SwitchBatch(BatchType.Vector);
        var brushIndex = RegisterBrush(cmd.Brush);
        var brushColor = cmd.Brush is SolidColorBrush solid ? solid.Color : Vector4.One;
        var local0 = new Vector2(cmd.Rect.X, cmd.Rect.Y);
        var local1 = new Vector2(cmd.Rect.Right, cmd.Rect.Y);
        var local2 = new Vector2(cmd.Rect.Right, cmd.Rect.Bottom);
        var local3 = new Vector2(cmd.Rect.X, cmd.Rect.Bottom);
        var gridParameters = new Vector2(cmd.RadiusX, cmd.RadiusY);
        var shapeType = EncodeShapeType(cmd, DotGridShapeType);
        var baseVertex = (uint)_vectorVerticesList.Count;

        var vertexStart = _vectorVerticesList.Count;
        CollectionsMarshal.SetCount(_vectorVerticesList, vertexStart + 4);
        var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(vertexStart, 4);
        vertices[0] = new VectorVertex(Vector2.Transform(local0, transform), brushColor, local0, brushIndex, gridParameters, cmd.Position2.X, cmd.Position2.Y, shapeType);
        vertices[1] = new VectorVertex(Vector2.Transform(local1, transform), brushColor, local1, brushIndex, gridParameters, cmd.Position2.X, cmd.Position2.Y, shapeType);
        vertices[2] = new VectorVertex(Vector2.Transform(local2, transform), brushColor, local2, brushIndex, gridParameters, cmd.Position2.X, cmd.Position2.Y, shapeType);
        vertices[3] = new VectorVertex(Vector2.Transform(local3, transform), brushColor, local3, brushIndex, gridParameters, cmd.Position2.X, cmd.Position2.Y, shapeType);

        var indexStart = _vectorIndicesList.Count;
        CollectionsMarshal.SetCount(_vectorIndicesList, indexStart + 6);
        var indices = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(indexStart, 6);
        indices[0] = baseVertex;
        indices[1] = baseVertex + 1;
        indices[2] = baseVertex + 2;
        indices[3] = baseVertex;
        indices[4] = baseVertex + 2;
        indices[5] = baseVertex + 3;

        if (_activeClipRect.HasValue)
        {
            for (var index = 0; index < vertices.Length; index++)
            {
                var vertex = vertices[index];
                vertex.Position = ClampToClip(vertex.Position);
                vertices[index] = vertex;
            }
        }
    }

    private void CompileDeviceDotGridCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        bool isLineGrid = cmd.RadiusY > 0f;
        if (cmd.Brush == null || !IsFiniteRect(cmd.Rect) || cmd.Rect.IsEmpty ||
            !float.IsFinite(cmd.Position2.X) || cmd.Position2.X <= 0f ||
            !float.IsFinite(cmd.Position2.Y) || cmd.Position2.Y <= 0f ||
            !float.IsFinite(cmd.RadiusX) || cmd.RadiusX <= 0f ||
            !float.IsFinite(cmd.RadiusY) || cmd.RadiusY < 0f ||
            (isLineGrid && (cmd.RadiusY > 100f ||
                cmd.RadiusY != MathF.Round(cmd.RadiusY))) ||
            !IsFiniteInvertibleAffine2D(transform))
        {
            return;
        }

        SwitchBatch(BatchType.Vector);
        float brushIndex = RegisterBrush(cmd.Brush);
        Vector4 brushColor = cmd.Brush is SolidColorBrush solid
            ? solid.Color
            : Vector4.One;
        Vector2 local0 = new(cmd.Rect.X, cmd.Rect.Y);
        Vector2 local1 = new(cmd.Rect.Right, cmd.Rect.Y);
        Vector2 local2 = new(cmd.Rect.Right, cmd.Rect.Bottom);
        Vector2 local3 = new(cmd.Rect.X, cmd.Rect.Bottom);
        float shapeType = EncodeShapeType(cmd, DeviceDotGridShapeType);
        uint baseVertex = (uint)_vectorVerticesList.Count;

        int vertexStart = _vectorVerticesList.Count;
        CollectionsMarshal.SetCount(_vectorVerticesList, vertexStart + 4);
        Span<VectorVertex> vertices = CollectionsMarshal.AsSpan(
            _vectorVerticesList).Slice(vertexStart, 4);
        float encodedRadiusOrWidth = isLineGrid ? -cmd.RadiusX : cmd.RadiusX;
        vertices[0] = new VectorVertex(
            Vector2.Transform(local0, transform), brushColor, local0,
            brushIndex, cmd.Position2, encodedRadiusOrWidth, cmd.RadiusY,
            shapeType);
        vertices[1] = new VectorVertex(
            Vector2.Transform(local1, transform), brushColor, local1,
            brushIndex, cmd.Position2, encodedRadiusOrWidth, cmd.RadiusY,
            shapeType);
        vertices[2] = new VectorVertex(
            Vector2.Transform(local2, transform), brushColor, local2,
            brushIndex, cmd.Position2, encodedRadiusOrWidth, cmd.RadiusY,
            shapeType);
        vertices[3] = new VectorVertex(
            Vector2.Transform(local3, transform), brushColor, local3,
            brushIndex, cmd.Position2, encodedRadiusOrWidth, cmd.RadiusY,
            shapeType);

        int indexStart = _vectorIndicesList.Count;
        CollectionsMarshal.SetCount(_vectorIndicesList, indexStart + 6);
        Span<uint> indices = CollectionsMarshal.AsSpan(
            _vectorIndicesList).Slice(indexStart, 6);
        indices[0] = baseVertex;
        indices[1] = baseVertex + 1;
        indices[2] = baseVertex + 2;
        indices[3] = baseVertex;
        indices[4] = baseVertex + 2;
        indices[5] = baseVertex + 3;

        // Draw-call scissoring owns clipping. Moving affine-quad vertices while
        // retaining their local coordinates would corrupt the derivative map.
    }

    private void CompileEllipseCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        SwitchBatch(BatchType.Vector);
        var stroke = ResolveStrokeCompileState(cmd, transform);
        var hasPathStroke = stroke.IsValid && (cmd.Pen!.HasDashPattern || cmd.Pen.UseWpfJoinSemantics);
        int startIndex = _vectorVerticesList.Count;
        var center = cmd.Position2;
        var rx = cmd.RadiusX;
        var ry = cmd.RadiusY;
        var shapeSize = new Vector2(2f * rx, 2f * ry);
        var ellipseShapeType = EncodeShapeType(cmd, 1f);
        var antialiasPadding = GetAnalyticPrimitiveLocalAntialiasPadding(transform);

        if (cmd.Brush != null)
        {
            float pad = antialiasPadding;
            var f0_pos = Vector2.Transform(new Vector2(center.X - rx - pad, center.Y - ry - pad), transform);
            var f1_pos = Vector2.Transform(new Vector2(center.X + rx + pad, center.Y - ry - pad), transform);
            var f2_pos = Vector2.Transform(new Vector2(center.X + rx + pad, center.Y + ry + pad), transform);
            var f3_pos = Vector2.Transform(new Vector2(center.X - rx - pad, center.Y + ry + pad), transform);

            float bIdx = RegisterBrush(cmd.Brush);
            var solidColor = (cmd.Brush is SolidColorBrush solid) ? solid.Color : new Vector4(center.X, center.Y, 0f, 0f);

            uint idxStart = (uint)_vectorVerticesList.Count;

            int originalVertexCount = _vectorVerticesList.Count;
            CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + 4);
            var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, 4);

            vertexSpan[0] = new VectorVertex(f0_pos, solidColor, new Vector2(-rx - pad, -ry - pad), bIdx, shapeSize, 0f, 0f, ellipseShapeType);
            vertexSpan[1] = new VectorVertex(f1_pos, solidColor, new Vector2(rx + pad, -ry - pad), bIdx, shapeSize, 0f, 0f, ellipseShapeType);
            vertexSpan[2] = new VectorVertex(f2_pos, solidColor, new Vector2(rx + pad, ry + pad), bIdx, shapeSize, 0f, 0f, ellipseShapeType);
            vertexSpan[3] = new VectorVertex(f3_pos, solidColor, new Vector2(-rx - pad, ry + pad), bIdx, shapeSize, 0f, 0f, ellipseShapeType);

            int originalIndexCount = _vectorIndicesList.Count;
            CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + 6);
            var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, 6);

            indexSpan[0] = idxStart;
            indexSpan[1] = idxStart + 1;
            indexSpan[2] = idxStart + 2;
            indexSpan[3] = idxStart;
            indexSpan[4] = idxStart + 2;
            indexSpan[5] = idxStart + 3;
        }

        if (stroke.IsValid && !hasPathStroke)
        {
            var pen = cmd.Pen!;
            float pad = stroke.LocalBoundsThickness / 2f + antialiasPadding;
            var p0_pos = Vector2.Transform(new Vector2(center.X - rx - pad, center.Y - ry - pad), transform);
            var p1_pos = Vector2.Transform(new Vector2(center.X + rx + pad, center.Y - ry - pad), transform);
            var p2_pos = Vector2.Transform(new Vector2(center.X + rx + pad, center.Y + ry + pad), transform);
            var p3_pos = Vector2.Transform(new Vector2(center.X - rx - pad, center.Y + ry + pad), transform);

            float penBrushIdx = RegisterBrush(pen.Brush);
            var penSolidColor = (pen.Brush is SolidColorBrush solidPen) ? solidPen.Color : new Vector4(center.X, center.Y, 0f, 0f);

            uint idxStart = (uint)_vectorVerticesList.Count;

            int originalVertexCount = _vectorVerticesList.Count;
            CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + 4);
            var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, 4);

            float shaderThickness = stroke.IsFixedDevice
                ? stroke.EncodedThickness
                : stroke.RetainedThickness;
            vertexSpan[0] = new VectorVertex(p0_pos, penSolidColor, new Vector2(-rx - pad, -ry - pad), penBrushIdx, shapeSize, 0f, shaderThickness, ellipseShapeType);
            vertexSpan[1] = new VectorVertex(p1_pos, penSolidColor, new Vector2(rx + pad, -ry - pad), penBrushIdx, shapeSize, 0f, shaderThickness, ellipseShapeType);
            vertexSpan[2] = new VectorVertex(p2_pos, penSolidColor, new Vector2(rx + pad, ry + pad), penBrushIdx, shapeSize, 0f, shaderThickness, ellipseShapeType);
            vertexSpan[3] = new VectorVertex(p3_pos, penSolidColor, new Vector2(-rx - pad, ry + pad), penBrushIdx, shapeSize, 0f, shaderThickness, ellipseShapeType);

            int originalIndexCount = _vectorIndicesList.Count;
            CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + 6);
            var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, 6);

            indexSpan[0] = idxStart;
            indexSpan[1] = idxStart + 1;
            indexSpan[2] = idxStart + 2;
            indexSpan[3] = idxStart;
            indexSpan[4] = idxStart + 2;
            indexSpan[5] = idxStart + 3;
        }

        if (_activeClipRect.HasValue)
        {
            var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
            for (int i = startIndex; i < vertices.Length; i++)
            {
                var v = vertices[i];
                v.Position = ClampToClip(v.Position);
                vertices[i] = v;
            }
        }

        if (hasPathStroke)
        {
            var strokePath = cmd.GeometryCache?.StrokePath ??
                RenderCommandGeometryCache.CreatePrimitiveStrokePath(cmd);
            if (strokePath != null)
            {
                CompileRetainedStrokePath(cmd, strokePath, stroke, transform);
            }
        }
    }

    private void CompileCircleCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        cmd.RadiusY = cmd.RadiusX;
        CompileEllipseCommand(cmd, transform);
    }

    private void CompileRoundedRectCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        var r = cmd.Rect;
        var stroke = ResolveStrokeCompileState(cmd, transform);
        var radiusX = Math.Min(MathF.Abs(cmd.RadiusX), r.Width / 2f);
        var radiusY = Math.Min(MathF.Abs(cmd.RadiusY), r.Height / 2f);

        if (radiusX <= 0f || radiusY <= 0f)
        {
            CompileRectCommand(cmd, transform);
            return;
        }

        if (MathF.Abs(radiusX - radiusY) > 0.0001f)
        {
            var pathCommand = cmd;
            pathCommand.Type = RenderCommandType.DrawPath;
            pathCommand.Path = cmd.GeometryCache?.StrokePath ??
                GetOrCreateRoundedRectanglePath(r, radiusX, radiusY);
            pathCommand.Transform = default;
            // Current recorders retain local pen thickness, so the lowered path can
            // preserve the immutable pen identity. Reconstruct only legacy commands
            // whose width was pre-scaled; otherwise unequal-radius rounded rectangles
            // would allocate one replacement pen on every stable replay.
            if (stroke.IsValid &&
                !cmd.IsPenThicknessLocal &&
                !cmd.Pen!.IsHairline)
            {
                pathCommand.Pen = CreatePenWithThickness(
                    cmd.Pen,
                    stroke.RetainedThickness);
                pathCommand.IsPenThicknessLocal = true;
            }
            CompilePathCommand(pathCommand, transform);
            return;
        }

        bool hasFill = cmd.Brush != null;
        bool hasPathStroke = stroke.IsValid && (cmd.Pen!.HasDashPattern || cmd.Pen.UseWpfJoinSemantics);
        bool hasStroke = stroke.IsValid && !hasPathStroke;
        bool isSolidRoundedCandidate = ActiveCompilationContext == null &&
            (hasFill || hasStroke) &&
            (!hasFill || cmd.Brush is SolidColorBrush) &&
            (!hasStroke || cmd.Pen!.Brush is SolidColorBrush) &&
            (!hasStroke || (!stroke.IsHairline && !stroke.IsFixedDevice));
        if (isSolidRoundedCandidate)
        {
            _currentSolidRoundedPrimitiveCount++;
        }

        bool useSolidRoundedPipeline = isSolidRoundedCandidate &&
            _previousSolidRoundedPrimitiveCount >= SolidRoundedSpecializationThreshold;
        SwitchBatch(useSolidRoundedPipeline ? BatchType.SolidRounded : BatchType.Vector);
        int startIndex = _vectorVerticesList.Count;
        var radius = radiusX;
        float wHalf = r.Width / 2f;
        float hHalf = r.Height / 2f;
        var shapeSize = new Vector2(r.Width, r.Height);
        var roundedRectShapeType = EncodeShapeType(cmd, 2f);
        var antialiasPadding = GetAnalyticPrimitiveLocalAntialiasPadding(transform);

        if (cmd.Brush != null)
        {
            float pad = antialiasPadding;
            var f0_pos = Vector2.Transform(new Vector2(r.X - pad, r.Y - pad), transform);
            var f1_pos = Vector2.Transform(new Vector2(r.X + r.Width + pad, r.Y - pad), transform);
            var f2_pos = Vector2.Transform(new Vector2(r.X + r.Width + pad, r.Y + r.Height + pad), transform);
            var f3_pos = Vector2.Transform(new Vector2(r.X - pad, r.Y + r.Height + pad), transform);

            float bIdx = useSolidRoundedPipeline ? 0f : RegisterBrush(cmd.Brush);
            var solidColor = (cmd.Brush is SolidColorBrush solid) ? solid.Color : new Vector4(r.X + wHalf, r.Y + hHalf, 0f, 0f);
            if (useSolidRoundedPipeline)
            {
                solidColor.W *= cmd.Brush.Opacity * _activeOpacity;
            }

            uint idxStart = (uint)_vectorVerticesList.Count;

            int originalVertexCount = _vectorVerticesList.Count;
            CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + 4);
            var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, 4);

            vertexSpan[0] = new VectorVertex(f0_pos, solidColor, new Vector2(-wHalf - pad, -hHalf - pad), bIdx, shapeSize, radius, 0f, roundedRectShapeType);
            vertexSpan[1] = new VectorVertex(f1_pos, solidColor, new Vector2(wHalf + pad, -hHalf - pad), bIdx, shapeSize, radius, 0f, roundedRectShapeType);
            vertexSpan[2] = new VectorVertex(f2_pos, solidColor, new Vector2(wHalf + pad, hHalf + pad), bIdx, shapeSize, radius, 0f, roundedRectShapeType);
            vertexSpan[3] = new VectorVertex(f3_pos, solidColor, new Vector2(-wHalf - pad, hHalf + pad), bIdx, shapeSize, radius, 0f, roundedRectShapeType);

            int originalIndexCount = _vectorIndicesList.Count;
            CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + 6);
            var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, 6);

            indexSpan[0] = idxStart;
            indexSpan[1] = idxStart + 1;
            indexSpan[2] = idxStart + 2;
            indexSpan[3] = idxStart;
            indexSpan[4] = idxStart + 2;
            indexSpan[5] = idxStart + 3;
        }

        if (hasStroke)
        {
            var pen = cmd.Pen!;
            float pad = stroke.LocalBoundsThickness / 2f + antialiasPadding;
            var p0_pos = Vector2.Transform(new Vector2(r.X - pad, r.Y - pad), transform);
            var p1_pos = Vector2.Transform(new Vector2(r.X + r.Width + pad, r.Y - pad), transform);
            var p2_pos = Vector2.Transform(new Vector2(r.X + r.Width + pad, r.Y + r.Height + pad), transform);
            var p3_pos = Vector2.Transform(new Vector2(r.X - pad, r.Y + r.Height + pad), transform);

            float penBrushIdx = useSolidRoundedPipeline ? 0f : RegisterBrush(pen.Brush);
            var penSolidColor = (pen.Brush is SolidColorBrush solidPen) ? solidPen.Color : new Vector4(r.X + wHalf, r.Y + hHalf, 0f, 0f);
            if (useSolidRoundedPipeline)
            {
                penSolidColor.W *= pen.Brush.Opacity * _activeOpacity;
            }

            uint idxStart = (uint)_vectorVerticesList.Count;

            int originalVertexCount = _vectorVerticesList.Count;
            CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + 4);
            var vertexSpan = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(originalVertexCount, 4);

            float shaderThickness = stroke.IsFixedDevice
                ? stroke.EncodedThickness
                : stroke.RetainedThickness;
            vertexSpan[0] = new VectorVertex(p0_pos, penSolidColor, new Vector2(-wHalf - pad, -hHalf - pad), penBrushIdx, shapeSize, radius, shaderThickness, roundedRectShapeType);
            vertexSpan[1] = new VectorVertex(p1_pos, penSolidColor, new Vector2(wHalf + pad, -hHalf - pad), penBrushIdx, shapeSize, radius, shaderThickness, roundedRectShapeType);
            vertexSpan[2] = new VectorVertex(p2_pos, penSolidColor, new Vector2(wHalf + pad, hHalf + pad), penBrushIdx, shapeSize, radius, shaderThickness, roundedRectShapeType);
            vertexSpan[3] = new VectorVertex(p3_pos, penSolidColor, new Vector2(-wHalf - pad, hHalf + pad), penBrushIdx, shapeSize, radius, shaderThickness, roundedRectShapeType);

            int originalIndexCount = _vectorIndicesList.Count;
            CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + 6);
            var indexSpan = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(originalIndexCount, 6);

            indexSpan[0] = idxStart;
            indexSpan[1] = idxStart + 1;
            indexSpan[2] = idxStart + 2;
            indexSpan[3] = idxStart;
            indexSpan[4] = idxStart + 2;
            indexSpan[5] = idxStart + 3;
        }

        if (_activeClipRect.HasValue)
        {
            var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
            for (int i = startIndex; i < vertices.Length; i++)
            {
                var v = vertices[i];
                v.Position = ClampToClip(v.Position);
                vertices[i] = v;
            }
        }

        if (hasPathStroke)
        {
            var strokePath = cmd.GeometryCache?.StrokePath ??
                RenderCommandGeometryCache.CreatePrimitiveStrokePath(cmd);
            if (strokePath != null)
            {
                CompileRetainedStrokePath(cmd, strokePath, stroke, transform);
            }
        }
    }

    private PathGeometry GetOrCreateRoundedRectanglePath(Rect rect, float radiusX, float radiusY)
    {
        var key = new RoundedRectanglePathKey(
            rect.X,
            rect.Y,
            rect.Width,
            rect.Height,
            radiusX,
            radiusY);
        if (_roundedRectanglePaths.TryGetValue(key, out var path))
        {
            return path;
        }

        if (_roundedRectanglePaths.Count >= MaximumRoundedRectanglePathCacheEntries)
        {
            _roundedRectanglePaths.Clear();
        }

        path = PrimitivePathGeometry.CreateRoundedRectangle(
            rect.X,
            rect.Y,
            rect.Width,
            rect.Height,
            radiusX,
            radiusY);
        _roundedRectanglePaths[key] = path;
        return path;
    }

    internal float RegisterBrush(Brush? brush) =>
        RegisterBrush(brush, _activeOpacity);

    private float RegisterBrush(Brush? brush, float semanticOpacity)
    {
        if (brush == null) return 0f;

        GpuBrush gpuBrush = new GpuBrush();
        PerlinNoiseBrush? perlinNoiseBrush = null;
        gpuBrush.Opacity = brush.Opacity * semanticOpacity;
        SetBrushCoordinateTransform(ref gpuBrush, Matrix4x4.Identity);
        var gradientStopStart = _activeGradientStops.Count;

        if (brush is SolidColorBrush solid)
        {
            gpuBrush.Type = 0;
            gpuBrush.Color0 = ConvertColorToWorkingSpace(solid.Color, solid.ColorSpace);
        }
        else if (brush is LinearGradientBrush linear)
        {
            gpuBrush.Type = 1;
            gpuBrush.StartPoint = linear.StartPoint;
            gpuBrush.EndPoint = linear.EndPoint;
            SetBrushCoordinateTransform(ref gpuBrush, linear.CoordinateTransform);
            gpuBrush.SpreadMethod = (uint)linear.SpreadMethod;
            gpuBrush.ColorInterpolationMode = IsLinearBlendingEnabled ? 0u : (uint)linear.ColorInterpolationMode;
            ApplyGradientStops(ref gpuBrush, linear.Stops, linear.ColorSpace);
        }
        else if (brush is RadialGradientBrush radial)
        {
            gpuBrush.Type = 2;
            gpuBrush.StartPoint = radial.GradientOrigin;
            gpuBrush.Center = radial.Center;
            gpuBrush.Radius = radial.RadiusX;
            gpuBrush.RadiusY = radial.RadiusY;
            SetBrushCoordinateTransform(ref gpuBrush, radial.CoordinateTransform);
            gpuBrush.SpreadMethod = (uint)radial.SpreadMethod;
            gpuBrush.ColorInterpolationMode = IsLinearBlendingEnabled ? 0u : (uint)radial.ColorInterpolationMode;
            ApplyGradientStops(ref gpuBrush, radial.Stops, radial.ColorSpace);
        }
        else if (brush is PathGradientBrush pathGradient)
        {
            gpuBrush.Type = 10;
            gpuBrush.Center = pathGradient.Center;
            gpuBrush.EndPoint = pathGradient.FocusScales;
            gpuBrush.Color0 = ConvertColorToWorkingSpace(pathGradient.CenterColor, pathGradient.ColorSpace);
            gpuBrush.Color1 = new Vector4(pathGradient.UsesPresetColors ? 1f : 0f, 0f, 0f, 0f);
            SetBrushCoordinateTransform(ref gpuBrush, pathGradient.CoordinateTransform);
            gpuBrush.SpreadMethod = (uint)pathGradient.SpreadMethod;
            gpuBrush.ColorInterpolationMode = IsLinearBlendingEnabled ? 0u : (uint)pathGradient.ColorInterpolationMode;
            if (!ApplyPathGradientRecords(ref gpuBrush, pathGradient))
            {
                gpuBrush = new GpuBrush
                {
                    Type = 0,
                    Opacity = 0f,
                    Color0 = Vector4.Zero
                };
                SetBrushCoordinateTransform(ref gpuBrush, Matrix4x4.Identity);
            }
        }
        else if (brush is TwoPointConicalGradientBrush conical)
        {
            gpuBrush.Type = 5;
            gpuBrush.StartPoint = conical.StartCenter;
            gpuBrush.Center = conical.EndCenter;
            gpuBrush.Radius = conical.StartRadius;
            gpuBrush.RadiusY = conical.EndRadius;
            SetBrushCoordinateTransform(ref gpuBrush, conical.CoordinateTransform);
            gpuBrush.SpreadMethod = (uint)conical.SpreadMethod;
            gpuBrush.ColorInterpolationMode = IsLinearBlendingEnabled ? 0u : (uint)conical.ColorInterpolationMode;
            ApplyGradientStops(ref gpuBrush, conical.Stops, conical.ColorSpace);
            if (conical.OutsideColor is { } outsideColor)
            {
                gpuBrush.SpreadMethod |= 0x80000000u;
                gpuBrush.Color0 = ConvertColorToWorkingSpace(outsideColor, conical.ColorSpace);
            }
        }
        else if (brush is SweepGradientBrush sweep)
        {
            gpuBrush.Type = 6;
            gpuBrush.Center = sweep.Center;
            gpuBrush.StartPoint = new Vector2(sweep.StartAngle, sweep.EndAngle);
            SetBrushCoordinateTransform(ref gpuBrush, sweep.CoordinateTransform);
            gpuBrush.SpreadMethod = (uint)sweep.SpreadMethod;
            gpuBrush.ColorInterpolationMode = IsLinearBlendingEnabled ? 0u : (uint)sweep.ColorInterpolationMode;
            ApplyGradientStops(ref gpuBrush, sweep.Stops, sweep.ColorSpace);
        }
        else if (brush is PerlinNoiseBrush perlin)
        {
            perlinNoiseBrush = perlin;
            gpuBrush.Type = 7;
            gpuBrush.StartPoint = ResolvePerlinNoiseFrequency(perlin.BaseFrequency, perlin.TileSize);
            gpuBrush.EndPoint = ResolvePerlinNoiseStitchData(gpuBrush.StartPoint, perlin.TileSize);
            gpuBrush.Center = perlin.TileSize;
            gpuBrush.Radius = NormalizePerlinNoiseSeed(perlin.Seed);
            gpuBrush.StopCount = (uint)Math.Clamp(perlin.NumOctaves, 0, 255);
            gpuBrush.SpreadMethod = perlin.IsTurbulence ? 1u : 0u;
            gpuBrush.ColorInterpolationMode = 1u;
            SetBrushCoordinateTransform(ref gpuBrush, perlin.CoordinateTransform);
        }
        else if (brush is HatchPatternBrush hatch)
        {
            gpuBrush.Type = 3;
            gpuBrush.Radius = hatch.Angle;
            gpuBrush.Center = new Vector2(hatch.Spacing, hatch.Thickness);
            gpuBrush.Color0 = ConvertColorToWorkingSpace(hatch.Color, hatch.ColorSpace);
            gpuBrush.StopCount = 1;
            SetBrushCoordinateTransform(ref gpuBrush, hatch.CoordinateTransform);
        }
        else if (brush is CrossHatchBrush crossHatch)
        {
            gpuBrush.Type = 4;
            gpuBrush.Radius = crossHatch.Angle;
            gpuBrush.Center = new Vector2(crossHatch.Spacing, crossHatch.Thickness);
            gpuBrush.Color0 = ConvertColorToWorkingSpace(crossHatch.Color, crossHatch.ColorSpace);
            gpuBrush.StopCount = 1;
            SetBrushCoordinateTransform(ref gpuBrush, crossHatch.CoordinateTransform);
        }
        else if (brush is HatchPatternSetBrush hatchSet)
        {
            gpuBrush.Type = 8;
            gpuBrush.Radius = hatchSet.Thickness;
            gpuBrush.Color0 = ConvertColorToWorkingSpace(hatchSet.Color, hatchSet.ColorSpace);
            gpuBrush.SpreadMethod = checked((uint)hatchSet.Families.Length);
            SetBrushCoordinateTransform(ref gpuBrush, hatchSet.CoordinateTransform);
            if (!ApplyHatchPatternSet(ref gpuBrush, hatchSet))
            {
                TrimGradientStops((uint)gradientStopStart);
                return 0f;
            }
        }
        else if (brush is TilePatternBrush tilePattern)
        {
            gpuBrush.Type = 9;
            gpuBrush.StopCount = (uint)tilePattern.Pattern;
            gpuBrush.StopOffset = (uint)(tilePattern.Pattern >> 32);
            gpuBrush.Color0 = ConvertColorToWorkingSpace(tilePattern.ForegroundColor, tilePattern.ColorSpace);
            gpuBrush.Color1 = ConvertColorToWorkingSpace(tilePattern.BackgroundColor, tilePattern.ColorSpace);
            SetBrushCoordinateTransform(
                ref gpuBrush,
                Matrix4x4.CreateTranslation(-tilePattern.Origin.X, -tilePattern.Origin.Y, 0f));
        }

        int brushHash = ComputeBrushHash(in gpuBrush);
        EnsureActiveBrushIndex();
        var activeBrushSpan = CollectionsMarshal.AsSpan(_activeBrushes);
        if (_activeBrushHead!.TryGetValue(brushHash, out int bucketIndex))
        {
            while (bucketIndex >= 0)
            {
                if (BrushesEqual(in activeBrushSpan[bucketIndex], in gpuBrush))
                {
                    TrimGradientStops((uint)gradientStopStart);
                    return (float)bucketIndex;
                }
                bucketIndex = _activeBrushNext![bucketIndex];
            }
        }

        if (perlinNoiseBrush != null && !ApplyPerlinNoiseTable(ref gpuBrush, perlinNoiseBrush.Seed))
        {
            gpuBrush.ColorInterpolationMode = 0u;
            brushHash = ComputeBrushHash(in gpuBrush);
        }

        if (_activeBrushes.Count < MaxBrushes)
        {
            int newIndex = _activeBrushes.Count;
            _activeBrushes.Add(gpuBrush);
            _activeBrushNext!.Add(_activeBrushHead.TryGetValue(brushHash, out int prevHead) ? prevHead : -1);
            _activeBrushHead[brushHash] = newIndex;
            return (float)newIndex;
        }

        TrimGradientStops((uint)gradientStopStart);
        return 0f;
    }

    private void ClearActiveBrushes()
    {
        _activeBrushes.Clear();
        _activeBrushHead?.Clear();
        _activeBrushNext?.Clear();
    }

    private void EnsureActiveBrushIndex()
    {
        if (_activeBrushHead == null || _activeBrushNext == null || _activeBrushNext.Count != _activeBrushes.Count)
        {
            RebuildActiveBrushIndex();
        }
    }

    private void RebuildActiveBrushIndex()
    {
        _activeBrushHead ??= new Dictionary<int, int>();
        _activeBrushNext ??= new List<int>();
        _activeBrushHead.Clear();
        _activeBrushNext.Clear();
        var span = CollectionsMarshal.AsSpan(_activeBrushes);
        for (int i = 0; i < span.Length; i++)
        {
            int hash = ComputeBrushHash(in span[i]);
            _activeBrushNext.Add(_activeBrushHead.TryGetValue(hash, out int prevHead) ? prevHead : -1);
            _activeBrushHead[hash] = i;
        }
    }

    private static int ComputeBrushHash(in GpuBrush b)
    {
        var hash = new HashCode();
        hash.Add(b.Type);
        hash.Add(b.Opacity);
        hash.Add(b.StartPoint);
        hash.Add(b.EndPoint);
        hash.Add(b.Center);
        hash.Add(b.Radius);
        hash.Add(b.RadiusY);
        hash.Add(b.SpreadMethod);
        hash.Add(b.ColorInterpolationMode);
        hash.Add(b.StopCount);
        hash.Add(b.Color0);
        hash.Add(b.Color1);
        hash.Add(b.Color2);
        hash.Add(b.Color3);
        hash.Add(b.Offsets);
        hash.Add(b.CoordinateTransform0);
        hash.Add(b.CoordinateTransform1);
        if (b.Type == 9)
        {
            hash.Add(b.StopOffset);
        }
        return hash.ToHashCode();
    }

    private bool BrushesEqual(in GpuBrush a, in GpuBrush b)
    {
        if (a.Type != b.Type ||
            a.Opacity != b.Opacity ||
            a.StartPoint != b.StartPoint ||
            a.EndPoint != b.EndPoint ||
            a.Center != b.Center ||
            a.Radius != b.Radius ||
            a.RadiusY != b.RadiusY ||
            a.SpreadMethod != b.SpreadMethod ||
            a.ColorInterpolationMode != b.ColorInterpolationMode ||
            a.StopCount != b.StopCount ||
            a.Color0 != b.Color0 ||
            a.Color1 != b.Color1 ||
            a.Color2 != b.Color2 ||
            a.Color3 != b.Color3 ||
            a.Color4 != b.Color4 ||
            a.Color5 != b.Color5 ||
            a.Color6 != b.Color6 ||
            a.Color7 != b.Color7 ||
            a.Offsets != b.Offsets ||
            a.Offsets1 != b.Offsets1 ||
            a.CoordinateTransform0 != b.CoordinateTransform0 ||
            a.CoordinateTransform1 != b.CoordinateTransform1)
        {
            return false;
        }

        if (a.Type == 9 && a.StopOffset != b.StopOffset)
        {
            return false;
        }

        return !UsesAuxiliaryBrushRecords(a.Type) || GradientStopsEqual(in a, in b);
    }

    private float RegisterTextStyle(
        Brush? brush,
        TextRenderingMode textRenderingMode)
    {
        var solid = brush as SolidColorBrush;
        Vector4 color = solid is not null
            ? ConvertColorToWorkingSpace(solid.Color, solid.ColorSpace)
            : Vector4.One;
        color.W *= (brush?.Opacity ?? 1f) * _activeOpacity;
        uint mode = (uint)textRenderingMode;
        var span = CollectionsMarshal.AsSpan(_activeTextStyles);
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i].TextRenderingMode == mode && span[i].Color == color)
            {
                return i;
            }
        }
        _activeTextStyles.Add(new GpuTextStyle
        {
            Color = color,
            TextRenderingMode = mode
        });
        return _activeTextStyles.Count - 1;
    }

    private bool GradientStopsEqual(in GpuBrush a, in GpuBrush b)
    {
        for (var i = 0; i < a.StopCount; i++)
        {
            var left = _activeGradientStops[(int)(a.StopOffset + i)];
            var right = _activeGradientStops[(int)(b.StopOffset + i)];
            if (left.Color != right.Color || left.Offset != right.Offset)
            {
                return false;
            }
        }

        return true;
    }

    private void TrimGradientStops(uint start)
    {
        if (start < _activeGradientStops.Count)
        {
            _activeGradientStops.RemoveRange((int)start, _activeGradientStops.Count - (int)start);
        }
    }

    private static bool UsesAuxiliaryBrushRecords(uint brushType)
    {
        return brushType == 1 || brushType == 2 || brushType == 5 ||
            brushType == 6 || brushType == 8 || brushType == 10;
    }

    private bool ApplyHatchPatternSet(
        ref GpuBrush gpuBrush,
        HatchPatternSetBrush brush)
    {
        const int recordsPerFamily = 4;
        ReadOnlySpan<HatchPatternLineFamily> families = brush.Families.Span;
        int recordCount = checked(families.Length * recordsPerFamily);
        if (recordCount > MaxGradientStops - _activeGradientStops.Count)
            return false;

        gpuBrush.StopOffset = checked((uint)_activeGradientStops.Count);
        gpuBrush.StopCount = checked((uint)recordCount);
        ReadOnlySpan<float> dashes = brush.Dashes.Span;
        Span<float> packedDashes = stackalloc float[HatchPatternSetBrush.MaximumDashCount];
        for (int i = 0; i < families.Length; i++)
        {
            HatchPatternLineFamily family = families[i];
            packedDashes.Clear();
            for (int dashIndex = 0; dashIndex < family.DashCount; dashIndex++)
                packedDashes[dashIndex] = dashes[family.DashOffset + dashIndex];

            _activeGradientStops.Add(new GpuGradientStop
            {
                Color = new Vector4(
                    family.BasePoint.X,
                    family.BasePoint.Y,
                    family.Direction.X,
                    family.Direction.Y),
                Offset = family.Spacing,
            });
            _activeGradientStops.Add(new GpuGradientStop
            {
                Color = new Vector4(
                    family.TangentShift,
                    family.DashPeriod,
                    family.DashCount,
                    0f),
            });
            _activeGradientStops.Add(new GpuGradientStop
            {
                Color = new Vector4(
                    packedDashes[0], packedDashes[1],
                    packedDashes[2], packedDashes[3]),
                Offset = packedDashes[4],
            });
            _activeGradientStops.Add(new GpuGradientStop
            {
                Color = new Vector4(packedDashes[5], 0f, 0f, 0f),
            });
        }
        return true;
    }

    private static void SetBrushCoordinateTransform(ref GpuBrush gpuBrush, Matrix4x4 transform)
    {
        gpuBrush.CoordinateTransform0 = new Vector4(transform.M11, transform.M21, transform.M41, 0f);
        gpuBrush.CoordinateTransform1 = new Vector4(transform.M12, transform.M22, transform.M42, 0f);
    }

    private bool ApplyPerlinNoiseTable(ref GpuBrush gpuBrush, float seed)
    {
        if (MaxGradientStops - _activeGradientStops.Count < PerlinNoiseTableEntryCount)
        {
            return false;
        }

        var normalizedSeed = NormalizePerlinNoiseSeed(seed);
        if (!_perlinNoiseTableCache.TryGetValue(normalizedSeed, out var table))
        {
            if (_perlinNoiseTableCache.Count >= MaxCachedPerlinNoiseTables)
            {
                _perlinNoiseTableCache.Clear();
            }

            table = CreatePerlinNoiseTable(normalizedSeed);
            _perlinNoiseTableCache.Add(normalizedSeed, table);
        }

        gpuBrush.StopOffset = (uint)_activeGradientStops.Count;
        _activeGradientStops.AddRange(table);
        return true;
    }

    private static GpuGradientStop[] CreatePerlinNoiseTable(int seed)
    {
        const int blockSize = 256;
        var latticeSelector = new byte[blockSize];
        var noise = new ushort[4][];
        for (var channel = 0; channel < noise.Length; channel++)
        {
            noise[channel] = new ushort[blockSize * 2];
            for (var i = 0; i < blockSize; i++)
            {
                latticeSelector[i] = (byte)i;
                noise[channel][i * 2] = (ushort)(NextPerlinNoiseRandom(ref seed) % (2 * blockSize));
                noise[channel][i * 2 + 1] = (ushort)(NextPerlinNoiseRandom(ref seed) % (2 * blockSize));
            }
        }

        for (var i = blockSize - 1; i > 0; i--)
        {
            var selected = NextPerlinNoiseRandom(ref seed) % blockSize;
            (latticeSelector[i], latticeSelector[selected]) = (latticeSelector[selected], latticeSelector[i]);
        }

        for (var channel = 0; channel < noise.Length; channel++)
        {
            var source = (ushort[])noise[channel].Clone();
            for (var i = 0; i < blockSize; i++)
            {
                var sourceIndex = latticeSelector[i] * 2;
                noise[channel][i * 2] = source[sourceIndex];
                noise[channel][i * 2 + 1] = source[sourceIndex + 1];
            }
        }

        var table = new GpuGradientStop[PerlinNoiseTableEntryCount];
        for (var i = 0; i < blockSize; i++)
        {
            var gradient0 = CreatePerlinNoiseGradient(noise[0][i * 2], noise[0][i * 2 + 1]);
            var gradient1 = CreatePerlinNoiseGradient(noise[1][i * 2], noise[1][i * 2 + 1]);
            var gradient2 = CreatePerlinNoiseGradient(noise[2][i * 2], noise[2][i * 2 + 1]);
            var gradient3 = CreatePerlinNoiseGradient(noise[3][i * 2], noise[3][i * 2 + 1]);
            table[i * 2] = new GpuGradientStop
            {
                Color = new Vector4(gradient0.X, gradient0.Y, gradient1.X, gradient1.Y),
                Offset = latticeSelector[i]
            };
            table[i * 2 + 1] = new GpuGradientStop
            {
                Color = new Vector4(gradient2.X, gradient2.Y, gradient3.X, gradient3.Y)
            };
        }

        return table;
    }

    private static Vector2 CreatePerlinNoiseGradient(ushort x, ushort y)
    {
        var gradient = new Vector2(
            (x - 256f) / 256f,
            (y - 256f) / 256f);
        var length = gradient.Length();
        if (length > float.Epsilon)
        {
            gradient /= length;
        }

        return new Vector2(
            QuantizePerlinNoiseGradient(gradient.X),
            QuantizePerlinNoiseGradient(gradient.Y));
    }

    private static float QuantizePerlinNoiseGradient(float value)
    {
        var encoded = Math.Clamp(
            (int)MathF.Floor((value + 1f) * 32767.5f + 0.5f),
            0,
            ushort.MaxValue);
        return encoded * (2f / ushort.MaxValue) - 1f;
    }

    private static int NextPerlinNoiseRandom(ref int seed)
    {
        const int amplitude = 16807;
        const int quotient = 127773;
        const int remainder = 2836;
        const int maximum = int.MaxValue;
        var result = amplitude * (seed % quotient) - remainder * (seed / quotient);
        if (result <= 0)
        {
            result += maximum;
        }

        seed = result;
        return result;
    }

    private static int NormalizePerlinNoiseSeed(float value)
    {
        const long maximumSeed = int.MaxValue - 1L;
        var truncated = Math.Truncate((double)value);
        var seed = truncated >= int.MaxValue
            ? (long)int.MaxValue
            : truncated <= int.MinValue
                ? (long)int.MinValue
                : (long)truncated;
        if (seed <= 0)
        {
            seed = -(seed % maximumSeed) + 1;
        }
        if (seed > maximumSeed)
        {
            seed = maximumSeed;
        }

        return (int)seed;
    }

    private static Vector2 ResolvePerlinNoiseFrequency(Vector2 frequency, Vector2 tileSize)
    {
        if (tileSize.X <= 0f || tileSize.Y <= 0f)
        {
            return frequency;
        }

        return new Vector2(
            ResolvePerlinNoiseFrequency(frequency.X, tileSize.X),
            ResolvePerlinNoiseFrequency(frequency.Y, tileSize.Y));
    }

    private static float ResolvePerlinNoiseFrequency(float frequency, float tileSize)
    {
        if (frequency == 0f)
        {
            return 0f;
        }

        var low = MathF.Floor(tileSize * frequency) / tileSize;
        var high = MathF.Ceiling(tileSize * frequency) / tileSize;
        return frequency / low < high / frequency ? low : high;
    }

    private static Vector2 ResolvePerlinNoiseStitchData(Vector2 frequency, Vector2 tileSize)
    {
        if (tileSize.X <= 0f || tileSize.Y <= 0f)
        {
            return Vector2.Zero;
        }

        return new Vector2(
            MathF.Floor(tileSize.X * frequency.X + 0.5f),
            MathF.Floor(tileSize.Y * frequency.Y + 0.5f));
    }

    private void ApplyGradientStops(
        ref GpuBrush gpuBrush,
        GradientStop[]? stops,
        ProGpuColorSpace? sourceColorSpace = null)
    {
        if (stops == null)
        {
            return;
        }

        var available = Math.Max(0, MaxGradientStops - _activeGradientStops.Count);
        var stopCount = Math.Min(stops.Length, available);
        gpuBrush.StopOffset = (uint)_activeGradientStops.Count;
        gpuBrush.StopCount = (uint)stopCount;
        for (var i = 0; i < stopCount; i++)
        {
            Vector4 stopColor = ConvertColorToWorkingSpace(stops[i].Color, sourceColorSpace);
            _activeGradientStops.Add(new GpuGradientStop
            {
                Color = stopColor,
                Offset = stops[i].Offset
            });
            switch (i)
            {
                case 0: gpuBrush.Color0 = stopColor; break;
                case 1: gpuBrush.Color1 = stopColor; break;
                case 2: gpuBrush.Color2 = stopColor; break;
                case 3: gpuBrush.Color3 = stopColor; break;
                case 4: gpuBrush.Color4 = stopColor; break;
                case 5: gpuBrush.Color5 = stopColor; break;
                case 6: gpuBrush.Color6 = stopColor; break;
                case 7: gpuBrush.Color7 = stopColor; break;
            }
        }

        var o0 = stopCount > 0 ? stops[0].Offset : 0f;
        var o1 = stopCount > 1 ? stops[1].Offset : 1f;
        var o2 = stopCount > 2 ? stops[2].Offset : 1f;
        var o3 = stopCount > 3 ? stops[3].Offset : 1f;
        var o4 = stopCount > 4 ? stops[4].Offset : 1f;
        var o5 = stopCount > 5 ? stops[5].Offset : 1f;
        var o6 = stopCount > 6 ? stops[6].Offset : 1f;
        var o7 = stopCount > 7 ? stops[7].Offset : 1f;
        gpuBrush.Offsets = new Vector4(o0, o1, o2, o3);
        gpuBrush.Offsets1 = new Vector4(o4, o5, o6, o7);
    }

    private bool ApplyPathGradientRecords(
        ref GpuBrush gpuBrush,
        PathGradientBrush brush)
    {
        ReadOnlySpan<Vector2> points = brush.BoundaryPoints.Span;
        ReadOnlySpan<Vector4> colors = brush.SurroundColors.Span;
        ReadOnlySpan<PathGradientBlendStop> blendStops = brush.BlendStops.Span;
        ReadOnlySpan<GradientStop> presetStops = brush.PresetStops.Span;
        int curveCount = brush.UsesPresetColors ? presetStops.Length : blendStops.Length;
        int recordCount = checked(points.Length * 2 + curveCount);
        if (!IsFinite(brush.Center) ||
            !IsFiniteVector4(brush.CenterColor) ||
            !IsFinite(brush.FocusScales) ||
            !IsFiniteInvertibleAffine2D(brush.CoordinateTransform) ||
            brush.SpreadMethod is < GradientSpreadMethod.Pad or > GradientSpreadMethod.Decal ||
            brush.ColorInterpolationMode is < GradientColorInterpolationMode.SRgbLinearInterpolation or > GradientColorInterpolationMode.ScRgbLinearInterpolation ||
            points.Length is < 2 or > PathGradientBrush.MaximumBoundaryPoints ||
            colors.Length != points.Length ||
            curveCount == 0 ||
            recordCount > MaxGradientStops - _activeGradientStops.Count)
        {
            return false;
        }

        for (int index = 0; index < points.Length; index++)
        {
            if (!IsFinite(points[index]) || !IsFiniteVector4(colors[index]))
            {
                return false;
            }
        }

        float previousOffset = float.NegativeInfinity;
        if (brush.UsesPresetColors)
        {
            foreach (GradientStop stop in presetStops)
            {
                if (!IsFiniteVector4(stop.Color) || !IsValidCurveOffset(stop.Offset, previousOffset))
                {
                    return false;
                }
                previousOffset = stop.Offset;
            }
        }
        else
        {
            foreach (PathGradientBlendStop stop in blendStops)
            {
                if (!float.IsFinite(stop.Factor) || stop.Factor is < 0f or > 1f ||
                    !IsValidCurveOffset(stop.Offset, previousOffset))
                {
                    return false;
                }
                previousOffset = stop.Offset;
            }
        }

        gpuBrush.StopOffset = checked((uint)_activeGradientStops.Count);
        gpuBrush.StopCount = checked((uint)recordCount);
        gpuBrush.Radius = points.Length;
        gpuBrush.RadiusY = curveCount;
        for (int index = 0; index < points.Length; index++)
        {
            Vector2 point = points[index];
            _activeGradientStops.Add(new GpuGradientStop
            {
                Color = new Vector4(point.X, point.Y, 0f, 0f)
            });
            _activeGradientStops.Add(new GpuGradientStop
            {
                Color = ConvertColorToWorkingSpace(colors[index], brush.ColorSpace)
            });
        }

        if (brush.UsesPresetColors)
        {
            foreach (GradientStop stop in presetStops)
            {
                _activeGradientStops.Add(new GpuGradientStop
                {
                    Color = ConvertColorToWorkingSpace(stop.Color, brush.ColorSpace),
                    Offset = stop.Offset
                });
            }
        }
        else
        {
            foreach (PathGradientBlendStop stop in blendStops)
            {
                _activeGradientStops.Add(new GpuGradientStop
                {
                    Color = new Vector4(stop.Factor, 0f, 0f, 0f),
                    Offset = stop.Offset
                });
            }
        }

        return true;

        static bool IsValidCurveOffset(float value, float prior) =>
            float.IsFinite(value) && value is >= 0f and <= 1f && value >= prior;
    }

    private bool TryGetCachedTextLayout(TextLayoutCacheKey key, out TextLayout? layout)
    {
        if (!_layoutCache.TryGetValue(key, out var entry))
        {
            layout = null;
            return false;
        }

        if (entry.LastUsedGeneration != _textLayoutCacheCompilationGeneration)
        {
            entry = entry with { LastUsedGeneration = _textLayoutCacheCompilationGeneration };
            _layoutCache[key] = entry;
            _layoutCacheUses.Enqueue(new TextLayoutCacheUse(key, _textLayoutCacheCompilationGeneration));
        }

        layout = entry.Layout;
        return true;
    }

    private void AddCachedTextLayout(TextLayoutCacheKey key, TextLayout layout)
    {
        int glyphCount = layout.Glyphs.Count;
        if (glyphCount > MaxCachedTextLayoutGlyphs)
        {
            return;
        }

        while ((_layoutCache.Count >= MaxCachedTextLayouts ||
                _cachedTextLayoutGlyphCount + glyphCount > MaxCachedTextLayoutGlyphs) &&
               TryEvictOldestTextLayout())
        {
        }

        _layoutCache.Add(
            key,
            new TextLayoutCacheEntry(
                layout,
                glyphCount,
                _textLayoutCacheCompilationGeneration));
        _layoutCacheUses.Enqueue(new TextLayoutCacheUse(key, _textLayoutCacheCompilationGeneration));
        _cachedTextLayoutGlyphCount += glyphCount;
    }

    private void TrimTextLayoutCache()
    {
        long oldestRetainedGeneration =
            _textLayoutCacheCompilationGeneration - RetainedTextLayoutCompilationGenerations + 1;
        while (_layoutCacheUses.TryPeek(out TextLayoutCacheUse use) &&
               use.Generation < oldestRetainedGeneration)
        {
            _layoutCacheUses.Dequeue();
            if (_layoutCache.TryGetValue(use.Key, out TextLayoutCacheEntry entry) &&
                entry.LastUsedGeneration == use.Generation)
                RemoveCachedTextLayout(use.Key, entry);
        }
    }

    private bool TryEvictOldestTextLayout()
    {
        while (_layoutCacheUses.TryDequeue(out TextLayoutCacheUse use))
        {
            if (!_layoutCache.TryGetValue(use.Key, out TextLayoutCacheEntry entry) ||
                entry.LastUsedGeneration != use.Generation)
            {
                continue;
            }

            RemoveCachedTextLayout(use.Key, entry);
            return true;
        }

        return false;
    }

    private void RemoveCachedTextLayout(TextLayoutCacheKey key, TextLayoutCacheEntry entry)
    {
        _cachedTextLayoutGlyphCount -= entry.GlyphCount;
        _layoutCache.Remove(key);
        ReturnTextLayout(entry.Layout);
    }

    private TextLayout RentTextLayout(
        string text,
        TtfFont font,
        float fontSize,
        float maxWidth,
        TextAlignment alignment,
        TextShapingOptions? shapingOptions)
    {
        if (_textLayoutPool.TryPop(out TextLayout? layout))
        {
            layout.Reset(text, font, fontSize, maxWidth, alignment, null, shapingOptions);
            return layout;
        }

        return new TextLayout(text, font, fontSize, maxWidth, alignment, null, shapingOptions);
    }

    private void ReturnTextLayout(TextLayout layout)
    {
        if (_textLayoutPool.Count >= MaxPooledTextLayouts ||
            layout.Glyphs.Capacity > MaxPooledTextLayoutGlyphCapacity)
        {
            return;
        }

        layout.ClearForReuse();
        _textLayoutPool.Push(layout);
    }

    private void CompileTextCommand(RenderCommand cmd, ITextLayoutProvider? textNode, Matrix4x4 transform)
    {
        GlyphCoverageTransferPolicy.Validate(cmd.GlyphCoverageTransfer, cmd.TextRenderingMode);
        if (cmd.TextHintingMode == TextHintingMode.IntegerPixel)
            throw new NotSupportedException("Integer glyph raster origins require explicit positioned glyphs.");

        cmd.TextRenderingMode = ResolveCachedTextRenderingMode(cmd.TextRenderingMode, _suppressCachedClearType);
        if (ActiveCompilationContext != null &&
            !ActiveCompilationContext.IsRecompiling &&
            ActiveCompilationContext.RetainedGlyphBuilder == null)
        {
            _compiledTextRecords.Add(new StaticTextRecord { Command = cmd, Transform = transform });
        }

        var activeTransform = transform;
        if (MathF.Abs(cmd.Rotation) > 0.0001f)
        {
            var localMat = Matrix4x4.CreateTranslation(-cmd.Position.X, -cmd.Position.Y, 0f) *
                           Matrix4x4.CreateRotationZ(cmd.Rotation) *
                           Matrix4x4.CreateTranslation(cmd.Position.X, cmd.Position.Y, 0f);
            activeTransform = localMat * transform;
        }

        var font = cmd.Font ?? textNode?.Font;
        if (font == null || cmd.Text == null) return;

        TextLayout? layout;
        if (textNode != null)
        {
            layout = textNode.GetOrUpdateLayout(_atlas);
        }
        else
        {
            float maxWidth = cmd.Rect.Width > 0f && float.IsFinite(cmd.Rect.Width)
                ? cmd.Rect.Width
                : 10000f;
            var key = new TextLayoutCacheKey(
                cmd.Text,
                font,
                cmd.FontSize,
                maxWidth,
                cmd.TextAlignment,
                cmd.TextShapingOptions);
            if (!TryGetCachedTextLayout(key, out layout))
            {
                layout = RentTextLayout(
                    cmd.Text,
                    font,
                    cmd.FontSize,
                    maxWidth,
                    cmd.TextAlignment,
                    cmd.TextShapingOptions);
                AddCachedTextLayout(key, layout);
            }
        }

        if (layout == null) return;

        bool usesGpuTextStyle =
            ActiveCompilationContext == null &&
            (cmd.Brush == null || cmd.Brush is SolidColorBrush);
        float bIdx = usesGpuTextStyle
            ? RegisterTextStyle(
                cmd.Brush,
                cmd.TextRenderingMode)
            : -1f;
        var brush = cmd.Brush as SolidColorBrush;
        var color = brush is not null
            ? ConvertColorToWorkingSpace(brush.Color, brush.ColorSpace)
            : new Vector4(1f, 1f, 1f, 1f);
        var effectiveColor = color;
        effectiveColor.W *=
            (cmd.Brush?.Opacity ?? 1f) * _activeOpacity;

        var layoutGlyphs = layout.Glyphs;
        var layoutGlyphCount = layoutGlyphs.Count;
        EnsureTextVertexCapacity(layoutGlyphCount * (cmd.IsBold ? 2 : 1));

        var staticZoom = ActiveCompilationContext?.StaticZoom ?? 1f;
        var (dpiScale, rasterFontSize, atlasToLogicalScale) = ResolveTextRasterization(
            cmd.FontSize,
            activeTransform,
            _currentDpiScale,
            staticZoom);
        if (cmd.UseLogicalGlyphAtlasResolution)
        {
            var logicalTargetSize = cmd.FontSize *
                TransformMetrics.GetStrokeScale(activeTransform) * staticZoom;
            rasterFontSize = ResolveGlyphRasterSize(logicalTargetSize);
            atlasToLogicalScale = cmd.FontSize / MathF.Max(rasterFontSize, 0.0001f);
        }
        var vectorGlyphRasterScale = cmd.UseLogicalGlyphAtlasResolution
            ? (float.IsFinite(staticZoom) && staticZoom > 0f ? staticZoom : 1f)
            : dpiScale;
        var fontScaleX = cmd.HasFontTransform && float.IsFinite(cmd.FontTransform.X)
            ? cmd.FontTransform.X
            : 1f;
        var fontSkewX = cmd.HasFontTransform && float.IsFinite(cmd.FontTransform.Y)
            ? cmd.FontTransform.Y
            : 0f;
        var glyphItalicSkew = (cmd.IsItalic ? 0.22f : 0f) - fontSkewX;
        var transformScale = TransformMetrics.GetStrokeScale(activeTransform);
        var atlasUpscale = atlasToLogicalScale
            * transformScale
            * staticZoom
            * MathF.Max(1f, MathF.Abs(fontScaleX));
        var textPathCoverageGamma = MathF.Abs(fontSkewX) > 0.0001f || fontScaleX < 0f
            ? TransformedTextPathCoverageGamma
            : GetActiveTextPathCoverageGamma(
                cmd.FontSize,
                activeTransform,
                transformScale,
                dpiScale);
        textPathCoverageGamma = GlyphCoverageTransferPolicy.VectorEncoding(cmd.GlyphCoverageTransfer, textPathCoverageGamma);
        bool isRotated = MathF.Abs(activeTransform.M12) > 0.0001f ||
                         MathF.Abs(activeTransform.M21) > 0.0001f ||
                         activeTransform.M11 < 0.0f ||
                         activeTransform.M22 < 0.0f ||
                         MathF.Abs(fontSkewX) > 0.0001f ||
                         fontScaleX < 0f;
        var basisX = new Vector2(activeTransform.M11, activeTransform.M12);
        var basisY = new Vector2(activeTransform.M21, activeTransform.M22);
        int passCount = cmd.IsBold ? 2 : 1;
        float boldOffset = cmd.FontSize * 0.035f;

        for (int glyphIndex = 0; glyphIndex < layoutGlyphCount; glyphIndex++)
        {
            var runGlyph = layoutGlyphs[glyphIndex];
            var glyphFont = runGlyph.Font ?? font;
            ushort glyphIdx = runGlyph.GlyphIndex;
            var colorLayers = glyphFont.HasColorGlyphs
                ? glyphFont.GetColorLayers(glyphIdx)
                : null;

            if (colorLayers != null && colorLayers.Count > 0)
            {
                if (IsVectorGlyphOutsideActiveClip(
                    runGlyph.Position + cmd.Position,
                    cmd.FontSize,
                    activeTransform,
                    fontScaleX))
                {
                    continue;
                }

                for (int layerIndex = 0; layerIndex < colorLayers.Count; layerIndex++)
                {
                    var layer = colorLayers[layerIndex];
                    var layerOutline = layer.Geometry ?? glyphFont.GetGlyphOutline(layer.GlyphId);
                    if (layerOutline == null) continue;

                    var layerPosition = runGlyph.Position + cmd.Position;
                    var layerScale = cmd.FontSize / glyphFont.UnitsPerEm;

                    CompileColorGlyphLayerPath(
                        layerOutline,
                        layer,
                        cmd,
                        layerScale,
                        layerPosition,
                        glyphItalicSkew,
                        textPathCoverageGamma,
                        activeTransform,
                        fontScaleX,
                        vectorGlyphRasterScale);
                }

                continue;
            }

            if (TryCompileRetainedGlyph(
                ActiveCompilationContext?.RetainedGlyphBuilder,
                glyphFont,
                glyphIdx,
                cmd,
                runGlyph.Position + cmd.Position,
                glyphItalicSkew,
                fontScaleX,
                textPathCoverageGamma,
                effectiveColor,
                activeTransform,
                passCount,
                boldOffset))
            {
                continue;
            }

            float baseCursorX = runGlyph.Position.X - runGlyph.Glyph.BearX;
            float baseCursorY = runGlyph.Position.Y - runGlyph.Glyph.BearY;

            if (_wavefrontFrameEnabled)
            {
                // The current Wavefront text instance does not retain shaping
                // presentation state (opacity, font transform, color layers,
                // masks, or ordered mixing with Atlas primitives). Preserve the
                // complete text contract by retrying the whole frame in Atlas.
                throw WavefrontFrameFallbackException.Instance;
            }

            var hasBitmapGlyph = glyphFont.HasBitmapGlyphs &&
                glyphFont.TryGetBitmapGlyph(glyphIdx, rasterFontSize, out _);

            if (!hasBitmapGlyph &&
                (cmd.UseVectorGlyphRendering || glyphFont.HasCffOutlines || atlasUpscale > 1.0001f))
            {
                CompileVectorGlyphFallback(
                    glyphFont,
                    glyphIdx,
                    cmd,
                    runGlyph.Position + cmd.Position,
                    glyphItalicSkew,
                    textPathCoverageGamma,
                    activeTransform,
                    fontScaleX,
                    vectorGlyphRasterScale);

                continue;
            }

            Vector2 transPos = Vector2.Transform(new Vector2(baseCursorX + cmd.Position.X, baseCursorY + cmd.Position.Y), activeTransform);
            var (subpixelX, snappedLogicalPos) = ResolveTextPlacement(
                transPos,
                dpiScale,
                rasterFontSize,
                isRotated,
                cmd.TextHintingMode);

            if (IsTextGlyphOutsideActiveClip(snappedLogicalPos, cmd.FontSize))
            {
                continue;
            }

            SwitchBatch(BatchType.Text);
            var info = _atlas.GetOrCreateGlyphByIndex(
                glyphFont,
                glyphIdx,
                rasterFontSize,
                subpixelX,
                cmd.PreferGlyphAtlas);
            if (info.Width == 0 || info.Height == 0)
            {
                CompileVectorGlyphFallback(
                    glyphFont,
                    glyphIdx,
                    cmd,
                    runGlyph.Position + cmd.Position,
                    glyphItalicSkew,
                    textPathCoverageGamma,
                    activeTransform,
                    fontScaleX,
                    vectorGlyphRasterScale);
                continue;
            }
            var glyphAtlasScale = atlasToLogicalScale * (info.RasterScale > 0f ? info.RasterScale : 1f);
            var glyphRenderWidth = info.RenderWidth > 0f ? info.RenderWidth : info.Width;
            var glyphRenderHeight = info.RenderHeight > 0f ? info.RenderHeight : info.Height;

            for (int pass = 0; pass < passCount; pass++)
            {
                float xOffset = pass * boldOffset;

                _textVerticesList.Add(new GlyphInstance
                {
                    SnappedLogicalPos = snappedLogicalPos,
                    BasisX = basisX,
                    BasisY = basisY,
                    BearSize = new Vector4(
                        info.BearX * fontScaleX,
                        info.BearY,
                        glyphRenderWidth * fontScaleX,
                        glyphRenderHeight),
                    TexCoords = new Vector4(info.X, info.Y, info.X + info.Width, info.Y + info.Height),
                    Color = usesGpuTextStyle ? color : effectiveColor,
                    ScaleBoldItalicUseMvp = new Vector4(
                        glyphAtlasScale,
                        xOffset,
                        glyphItalicSkew,
                        EncodeTextFlags(
                            ActiveCompilationContext != null,
                            usesGpuTextStyle
                                ? TextRenderingMode.Grayscale
                                : cmd.TextRenderingMode,
                            info.IsColorBitmap, cmd.GlyphCoverageTransfer)),
                    BrushIndex = bIdx,
                    Padding = 0f
                });
                if (!usesGpuTextStyle)
                {
                    _legacyTextVertexCount++;
                }
            }
        }
    }

    private void CompileGlyphRunCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        GlyphCoverageTransferPolicy.Validate(cmd.GlyphCoverageTransfer, cmd.TextRenderingMode);
        if (cmd.TextHintingMode == TextHintingMode.IntegerPixel &&
            (ActiveCompilationContext?.RetainedGlyphBuilder != null ||
             !IntegerGlyphRasterOrigin.IsSupported(cmd, transform,
                 _currentDpiScale * (ActiveCompilationContext?.StaticZoom ?? 1f))))
            throw new NotSupportedException("Unsupported integer glyph raster-origin command or physical frame.");
        cmd.TextRenderingMode = ResolveCachedTextRenderingMode(cmd.TextRenderingMode, _suppressCachedClearType);
        if (ActiveCompilationContext != null &&
            !ActiveCompilationContext.IsRecompiling &&
            ActiveCompilationContext.RetainedGlyphBuilder == null)
        {
            _compiledTextRecords.Add(new StaticTextRecord { Command = cmd, Transform = transform });
        }

        var activeTransform = transform;
        if (MathF.Abs(cmd.Rotation) > 0.0001f)
        {
            var localMat = Matrix4x4.CreateTranslation(-cmd.Position.X, -cmd.Position.Y, 0f) *
                           Matrix4x4.CreateRotationZ(cmd.Rotation) *
                           Matrix4x4.CreateTranslation(cmd.Position.X, cmd.Position.Y, 0f);
            activeTransform = localMat * activeTransform;
        }

        var font = cmd.Font;
        if (font == null || cmd.GlyphIndices == null || cmd.GlyphPositions == null) return;
        int glyphRangeStart = cmd.GlyphRangeCount > 0
            ? cmd.GlyphRangeStart
            : 0;
        int glyphRangeCount = cmd.GlyphRangeCount > 0
            ? cmd.GlyphRangeCount
            : Math.Min(cmd.GlyphIndices.Length, cmd.GlyphPositions.Length);
        if (glyphRangeStart < 0 ||
            glyphRangeCount <= 0 ||
            glyphRangeStart > cmd.GlyphIndices.Length - glyphRangeCount ||
            glyphRangeStart > cmd.GlyphPositions.Length - glyphRangeCount)
        {
            return;
        }

        bool usesGpuTextStyle =
            ActiveCompilationContext == null &&
            (cmd.Brush == null || cmd.Brush is SolidColorBrush);
        float bIdx = usesGpuTextStyle
            ? RegisterTextStyle(
                cmd.Brush,
                cmd.TextRenderingMode)
            : -1f;
        var brush = cmd.Brush as SolidColorBrush;
        var color = brush is not null
            ? ConvertColorToWorkingSpace(brush.Color, brush.ColorSpace)
            : new Vector4(1f, 1f, 1f, 1f);
        var effectiveColor = color;
        effectiveColor.W *=
            (cmd.Brush?.Opacity ?? 1f) * _activeOpacity;

        EnsureTextVertexCapacity(glyphRangeCount * (cmd.IsBold ? 2 : 1));

        var staticZoom = ActiveCompilationContext?.StaticZoom ?? 1f;
        var (dpiScale, rasterFontSize, atlasToLogicalScale) = ResolveTextRasterization(
            cmd.FontSize,
            activeTransform,
            _currentDpiScale,
            staticZoom);
        if (cmd.UseLogicalGlyphAtlasResolution)
        {
            var logicalTargetSize = cmd.FontSize *
                TransformMetrics.GetStrokeScale(activeTransform) * staticZoom;
            rasterFontSize = ResolveGlyphRasterSize(logicalTargetSize);
            atlasToLogicalScale = cmd.FontSize / MathF.Max(rasterFontSize, 0.0001f);
        }
        var vectorGlyphRasterScale = cmd.UseLogicalGlyphAtlasResolution
            ? (float.IsFinite(staticZoom) && staticZoom > 0f ? staticZoom : 1f)
            : dpiScale;
        var fontScaleX = cmd.HasFontTransform && float.IsFinite(cmd.FontTransform.X)
            ? cmd.FontTransform.X
            : 1f;
        var fontSkewX = cmd.HasFontTransform && float.IsFinite(cmd.FontTransform.Y)
            ? cmd.FontTransform.Y
            : 0f;
        var glyphItalicSkew = (cmd.IsItalic ? 0.22f : 0f) - fontSkewX;
        var transformScale = TransformMetrics.GetStrokeScale(activeTransform);
        var atlasUpscale = atlasToLogicalScale
            * transformScale
            * staticZoom
            * MathF.Max(1f, MathF.Abs(fontScaleX));
        var textPathCoverageGamma = MathF.Abs(fontSkewX) > 0.0001f || fontScaleX < 0f
            ? TransformedTextPathCoverageGamma
            : GetActiveTextPathCoverageGamma(
                cmd.FontSize,
                activeTransform,
                transformScale,
                dpiScale);
        textPathCoverageGamma = GlyphCoverageTransferPolicy.VectorEncoding(cmd.GlyphCoverageTransfer, textPathCoverageGamma);

        bool isRotated = MathF.Abs(activeTransform.M12) > 0.0001f ||
                         MathF.Abs(activeTransform.M21) > 0.0001f ||
                         activeTransform.M11 < 0.0f ||
                         activeTransform.M22 < 0.0f ||
                         MathF.Abs(fontSkewX) > 0.0001f ||
                         fontScaleX < 0f;
        var basisX = new Vector2(activeTransform.M11, activeTransform.M12);
        var basisY = new Vector2(activeTransform.M21, activeTransform.M22);
        int passCount = cmd.IsBold ? 2 : 1;
        float boldOffset = cmd.FontSize * 0.035f;

        int glyphRangeEnd = glyphRangeStart + glyphRangeCount;
        for (int i = glyphRangeStart; i < glyphRangeEnd; i++)
        {
            ushort glyphIdx = cmd.GlyphIndices[i];
            Vector2 position = cmd.GlyphPositions[i];

            var colorLayers = font.HasColorGlyphs
                ? font.GetColorLayers(glyphIdx)
                : null;

            if (colorLayers != null && colorLayers.Count > 0)
            {
                if (IsVectorGlyphOutsideActiveClip(
                    position + cmd.Position,
                    cmd.FontSize,
                    activeTransform,
                    fontScaleX))
                {
                    continue;
                }

                for (int layerIndex = 0; layerIndex < colorLayers.Count; layerIndex++)
                {
                    var layer = colorLayers[layerIndex];
                    var layerOutline = layer.Geometry ?? font.GetGlyphOutline(layer.GlyphId);
                    if (layerOutline == null) continue;

                    var layerPosition = position + cmd.Position;
                    var layerScale = cmd.FontSize / font.UnitsPerEm;

                    CompileColorGlyphLayerPath(
                        layerOutline,
                        layer,
                        cmd,
                        layerScale,
                        layerPosition,
                        glyphItalicSkew,
                        textPathCoverageGamma,
                        activeTransform,
                        fontScaleX,
                        vectorGlyphRasterScale);
                }

                continue;
            }

            if (TryCompileRetainedGlyph(
                ActiveCompilationContext?.RetainedGlyphBuilder,
                font,
                glyphIdx,
                cmd,
                position + cmd.Position,
                glyphItalicSkew,
                fontScaleX,
                textPathCoverageGamma,
                effectiveColor,
                activeTransform,
                passCount,
                boldOffset))
            {
                continue;
            }

            var hasBitmapGlyph = font.HasBitmapGlyphs &&
                font.TryGetBitmapGlyph(glyphIdx, rasterFontSize, out _);
            if (!hasBitmapGlyph &&
                (cmd.UseVectorGlyphRendering ||
                 (!cmd.PreferGlyphAtlas &&
                  (font.HasCffOutlines || atlasUpscale > 1.0001f))))
            {
                CompileVectorGlyphFallback(
                    font,
                    glyphIdx,
                    cmd,
                    position + cmd.Position,
                    glyphItalicSkew,
                    textPathCoverageGamma,
                    activeTransform,
                    fontScaleX,
                    vectorGlyphRasterScale);

                continue;
            }

            float baseCursorX = position.X;
            float baseCursorY = position.Y;

            Vector2 transPos = Vector2.Transform(new Vector2(baseCursorX + cmd.Position.X, baseCursorY + cmd.Position.Y), activeTransform);
            var (subpixelX, snappedLogicalPos) = ResolveTextPlacement(
                transPos,
                dpiScale,
                rasterFontSize,
                isRotated,
                cmd.TextHintingMode);

            if (IsTextGlyphOutsideActiveClip(snappedLogicalPos, cmd.FontSize))
            {
                continue;
            }

            SwitchBatch(BatchType.Text);
            var info = _atlas.GetOrCreateGlyphByIndex(
                font,
                glyphIdx,
                rasterFontSize,
                subpixelX,
                cmd.PreferGlyphAtlas);
            if (info.Width == 0 || info.Height == 0)
            {
                // Capacity fallback keeps the already resolved physical origin. Place
                // an origin-relative outline with the same basis, avoiding inverse-
                // transform/recomposition rounding and mutation of source positions.
                var fallbackTransform = activeTransform;
                var fallbackPosition = position + cmd.Position;
                if (cmd.TextHintingMode == TextHintingMode.IntegerPixel)
                {
                    fallbackPosition = Vector2.Zero;
                    fallbackTransform.M41 = snappedLogicalPos.X;
                    fallbackTransform.M42 = snappedLogicalPos.Y;
                }
                CompileVectorGlyphFallback(
                    font,
                    glyphIdx,
                    cmd,
                    fallbackPosition,
                    glyphItalicSkew,
                    textPathCoverageGamma,
                    fallbackTransform,
                    fontScaleX,
                    vectorGlyphRasterScale);
                continue;
            }
            var glyphAtlasScale = atlasToLogicalScale * (info.RasterScale > 0f ? info.RasterScale : 1f);
            var glyphRenderWidth = info.RenderWidth > 0f ? info.RenderWidth : info.Width;
            var glyphRenderHeight = info.RenderHeight > 0f ? info.RenderHeight : info.Height;

            for (int pass = 0; pass < passCount; pass++)
            {
                float xOffset = pass * boldOffset;

                _textVerticesList.Add(new GlyphInstance
                {
                    SnappedLogicalPos = snappedLogicalPos,
                    BasisX = basisX,
                    BasisY = basisY,
                    BearSize = new Vector4(
                        info.BearX * fontScaleX,
                        info.BearY,
                        glyphRenderWidth * fontScaleX,
                        glyphRenderHeight),
                    TexCoords = new Vector4(info.X, info.Y, info.X + info.Width, info.Y + info.Height),
                    Color = usesGpuTextStyle ? color : effectiveColor,
                    ScaleBoldItalicUseMvp = new Vector4(
                        glyphAtlasScale,
                        xOffset,
                        glyphItalicSkew,
                        EncodeTextFlags(
                            ActiveCompilationContext != null,
                            usesGpuTextStyle
                                ? TextRenderingMode.Grayscale
                                : cmd.TextRenderingMode,
                            info.IsColorBitmap, cmd.GlyphCoverageTransfer)),
                    BrushIndex = bIdx,
                    Padding = 0f
                });
                if (!usesGpuTextStyle)
                {
                    _legacyTextVertexCount++;
                }
            }
        }
    }

    private bool IsTextGlyphOutsideActiveClip(Vector2 snappedLogicalPosition, float fontSize)
    {
        if (!_activeClipRect.HasValue || _useGpuTransformsActive)
        {
            return false;
        }

        // Match the existing conservative text bounds, but evaluate them before
        // requesting atlas residency so clipped glyphs do not consume CPU, GPU,
        // or atlas memory. Bold and italic offsets remain inside this margin.
        float halfSize = fontSize * 2f;
        float minX = snappedLogicalPosition.X - halfSize;
        float maxX = snappedLogicalPosition.X + halfSize;
        float minY = snappedLogicalPosition.Y - halfSize;
        float maxY = snappedLogicalPosition.Y + halfSize;

        var clip = _activeClipRect.Value;
        float clipRight = clip.X + clip.Width;
        float clipBottom = clip.Y + clip.Height;
        return maxX <= clip.X || minX >= clipRight || maxY <= clip.Y || minY >= clipBottom;
    }

    private bool IsVectorGlyphOutsideActiveClip(
        Vector2 position,
        float fontSize,
        Matrix4x4 transform,
        float scaleX)
    {
        var transformedPosition = Vector2.Transform(position, transform);
        var transformedFontSize = fontSize
            * TransformMetrics.GetStrokeScale(transform)
            * MathF.Max(1f, MathF.Abs(scaleX));
        return IsTextGlyphOutsideActiveClip(transformedPosition, transformedFontSize);
    }

    private static bool TryCompileRetainedGlyph(
        RetainedGlyphGeometryBuilder? builder,
        TtfFont font,
        ushort glyphIndex,
        RenderCommand command,
        Vector2 position,
        float italicSkew,
        float scaleX,
        float coverageGamma,
        Vector4 color,
        Matrix4x4 activeTransform,
        int passCount,
        float boldOffset)
    {
        if (builder == null ||
            command.Brush is not SolidColorBrush ||
            !builder.TryGetOrAddGlyph(
                font,
                glyphIndex,
                out var recordIndex,
                out var minBounds,
                out var maxBounds))
        {
            return false;
        }

        var emScale = command.FontSize / font.UnitsPerEm;
        var sampleGrid = command.TextRenderingMode == TextRenderingMode.Aliased
            ? PathAtlas.StandardCoverageSampleGrid
            : PathAtlas.HighPrecisionCoverageSampleGrid;
        for (var pass = 0; pass < passCount; pass++)
        {
            var glyphTransform = new Matrix4x4(
                emScale * scaleX, 0f, 0f, 0f,
                emScale * italicSkew, -emScale, 0f, 0f,
                0f, 0f, 1f, 0f,
                position.X + pass * boldOffset, position.Y, 0f, 1f) * activeTransform;
            builder.AddInstance(
                glyphTransform,
                color,
                minBounds,
                maxBounds,
                recordIndex,
                coverageGamma,
                sampleGrid);
        }

        return true;
    }

    private void CompileVectorGlyphFallback(
        TtfFont font,
        ushort glyphIndex,
        RenderCommand command,
        Vector2 position,
        float italicSkew,
        float pathCoverageGamma,
        Matrix4x4 activeTransform,
        float scaleX,
        float rasterScale)
    {
        if (IsVectorGlyphOutsideActiveClip(
            position,
            command.FontSize,
            activeTransform,
            scaleX))
        {
            return;
        }

        var outline = font.GetGlyphOutline(glyphIndex);
        if (outline is null)
        {
            return;
        }

        int passCount = command.IsBold ? 2 : 1;
        float boldOffset = command.FontSize * 0.035f;
        for (int pass = 0; pass < passCount; pass++)
        {
            CompileVectorGlyphPath(
                outline,
                command,
                command.FontSize / font.UnitsPerEm,
                position,
                italicSkew,
                pass * boldOffset,
                pathCoverageGamma,
                activeTransform,
                scaleX,
                rasterScale);
        }
    }

    private void CompileVectorGlyphPath(
        PathGeometry outline,
        RenderCommand textCommand,
        float emScale,
        Vector2 position,
        float italicSkew,
        float xOffset,
        float pathCoverageGamma,
        Matrix4x4 activeTransform,
        float scaleX = 1f,
        float rasterScale = 1f)
    {
        var positioned = position + new Vector2(xOffset, 0f);
        PathGeometry positionedOutline;
        Matrix4x4 placementTransform;

        if (IsFinite(positioned))
        {
            var integralPosition = new Vector2(MathF.Floor(positioned.X), MathF.Floor(positioned.Y));
            var fractionalPosition = positioned - integralPosition;
            var rasterPhase = new Vector2(
                QuantizeVectorGlyphPhase(fractionalPosition.X),
                QuantizeVectorGlyphPhase(fractionalPosition.Y));
            var key = new VectorGlyphPathCacheKey(
                outline,
                emScale,
                rasterPhase,
                italicSkew,
                scaleX,
                UsesSvgCoordinates: false);

            if (!_vectorGlyphPathCache.TryGetValue(key, out positionedOutline!))
            {
                if (_vectorGlyphPathCache.Count >= MaxCachedVectorGlyphPaths)
                {
                    _vectorGlyphPathCache.Clear();
                }

                positionedOutline = CreatePositionedGlyphOutline(
                    outline,
                    emScale,
                    rasterPhase,
                    italicSkew,
                    scaleX: scaleX);
                _vectorGlyphPathCache[key] = positionedOutline;
            }

            placementTransform = Matrix4x4.CreateTranslation(
                positioned.X - rasterPhase.X,
                positioned.Y - rasterPhase.Y,
                0f) * activeTransform;
        }
        else
        {
            positionedOutline = CreatePositionedGlyphOutline(
                outline,
                emScale,
                positioned,
                italicSkew,
                scaleX: scaleX);
            placementTransform = activeTransform;
        }

        CompilePathCommand(
            new RenderCommand
            {
                Type = RenderCommandType.DrawPath,
                Path = positionedOutline,
                Brush = textCommand.Brush,
                IsEdgeAliased = textCommand.TextRenderingMode == TextRenderingMode.Aliased,
                PathSampleGrid = textCommand.TextRenderingMode == TextRenderingMode.Aliased
                    ? PathAtlas.StandardCoverageSampleGrid
                    : PathAtlas.HighPrecisionCoverageSampleGrid,
                PathCoverageGamma = pathCoverageGamma
            },
            placementTransform,
            subpixelPhaseGrid: VectorGlyphDeviceSubpixelPhaseGrid,
            quantizeScale: true,
            rasterScale: rasterScale,
            glyphCoverageTransfer: textCommand.GlyphCoverageTransfer);
    }

    private void CompileColorGlyphLayerPath(
        PathGeometry outline,
        FontColorLayer layer,
        RenderCommand textCommand,
        float emScale,
        Vector2 position,
        float italicSkew,
        float pathCoverageGamma,
        Matrix4x4 activeTransform,
        float scaleX,
        float rasterScale)
    {
        PathGeometry positionedOutline;
        Matrix4x4 placementTransform;
        Vector2 brushPosition;

        if (IsFinite(position))
        {
            var integralPosition = new Vector2(MathF.Floor(position.X), MathF.Floor(position.Y));
            var fractionalPosition = position - integralPosition;
            var rasterPhase = new Vector2(
                QuantizeVectorGlyphPhase(fractionalPosition.X),
                QuantizeVectorGlyphPhase(fractionalPosition.Y));
            var key = new VectorGlyphPathCacheKey(
                outline,
                emScale,
                rasterPhase,
                italicSkew,
                scaleX,
                layer.UsesSvgCoordinates);

            if (!_vectorGlyphPathCache.TryGetValue(key, out positionedOutline!))
            {
                if (_vectorGlyphPathCache.Count >= MaxCachedVectorGlyphPaths)
                {
                    _vectorGlyphPathCache.Clear();
                }

                positionedOutline = CreatePositionedGlyphOutline(
                    outline,
                    emScale,
                    rasterPhase,
                    italicSkew,
                    usesSvgCoordinates: layer.UsesSvgCoordinates,
                    scaleX: scaleX);
                _vectorGlyphPathCache[key] = positionedOutline;
            }

            brushPosition = rasterPhase;
            placementTransform = Matrix4x4.CreateTranslation(
                position.X - rasterPhase.X,
                position.Y - rasterPhase.Y,
                0f) * activeTransform;
        }
        else
        {
            positionedOutline = CreatePositionedGlyphOutline(
                outline,
                emScale,
                position,
                italicSkew,
                usesSvgCoordinates: layer.UsesSvgCoordinates,
                scaleX: scaleX);
            brushPosition = position;
            placementTransform = activeTransform;
        }

        CompilePathCommand(
            new RenderCommand
            {
                Type = RenderCommandType.DrawPath,
                Path = positionedOutline,
                Brush = CreatePositionedColorLayerBrush(layer, emScale, brushPosition),
                IsEdgeAliased = textCommand.TextRenderingMode == TextRenderingMode.Aliased,
                PathSampleGrid = textCommand.TextRenderingMode == TextRenderingMode.Aliased
                    ? PathAtlas.StandardCoverageSampleGrid
                    : PathAtlas.HighPrecisionCoverageSampleGrid,
                PathCoverageGamma = pathCoverageGamma
            },
            placementTransform,
            subpixelPhaseGrid: VectorGlyphDeviceSubpixelPhaseGrid,
            quantizeScale: true,
            rasterScale: rasterScale,
            glyphCoverageTransfer: textCommand.GlyphCoverageTransfer);
    }

    private float GetActiveTextPathCoverageGamma(
        float fontSize,
        Matrix4x4 transform,
        float transformScale,
        float effectiveDpiScale)
    {
        if (_useGpuTransformsActive)
        {
            transform *= _cameraViewMatrix;
            transformScale = TransformMetrics.GetStrokeScale(transform);
        }
        return GetTextPathCoverageGamma(fontSize, transform, transformScale, effectiveDpiScale);
    }

    private static float GetTextPathCoverageGamma(
        float fontSize,
        Matrix4x4 transform,
        float transformScale,
        float effectiveDpiScale)
    {
        const float epsilon = 0.0001f;
        var hasNonAxisAlignedBasis = MathF.Abs(transform.M12) > epsilon ||
            MathF.Abs(transform.M21) > epsilon;
        var hasReflectedBasis = transform.M11 < 0f || transform.M22 < 0f;
        if (hasNonAxisAlignedBasis || hasReflectedBasis)
        {
            return TransformedTextPathCoverageGamma;
        }

        var pixelSize = MathF.Abs(fontSize) * transformScale * effectiveDpiScale;
        return float.IsFinite(pixelSize) && pixelSize >= LargeTextPathCoveragePixelThreshold
            ? LargeTextPathCoverageGamma
            : SmallTextPathCoverageGamma;
    }

    private static PathGeometry CreatePositionedGlyphOutline(
        PathGeometry outline,
        float emScale,
        Vector2 position,
        float italicSkew = 0f,
        float xOffset = 0f,
        bool usesSvgCoordinates = false,
        float scaleX = 1f)
    {
        var orientedItalicSkew = usesSvgCoordinates ? -italicSkew : italicSkew;
        Vector2 TransformPoint(Vector2 point) => new(
            position.X + (point.X * scaleX + point.Y * orientedItalicSkew) * emScale + xOffset,
            position.Y + point.Y * emScale * (usesSvgCoordinates ? 1f : -1f));

        var transformedOutline = new PathGeometry { FillRule = outline.FillRule };
        var figures = outline.Figures;
        for (var figureIndex = 0; figureIndex < figures.Count; figureIndex++)
        {
            var figure = figures[figureIndex];
            var transformedFigure = new PathFigure(TransformPoint(figure.StartPoint), figure.IsClosed)
            {
                IsFilled = figure.IsFilled,
                StrokeStartLineCap = figure.StrokeStartLineCap,
                StrokeEndLineCap = figure.StrokeEndLineCap
            };
            var segments = figure.Segments;
            for (var segmentIndex = 0; segmentIndex < segments.Count; segmentIndex++)
            {
                switch (segments[segmentIndex])
                {
                    case LineSegment line:
                        transformedFigure.Segments.Add(new LineSegment(
                            TransformPoint(line.Point),
                            line.IsSmoothJoin,
                            line.IsStroked));
                        break;
                    case QuadraticBezierSegment quadratic:
                        transformedFigure.Segments.Add(new QuadraticBezierSegment(
                            TransformPoint(quadratic.ControlPoint),
                            TransformPoint(quadratic.Point),
                            quadratic.IsSmoothJoin,
                            quadratic.IsStroked));
                        break;
                    case RationalQuadraticBezierSegment rationalQuadratic:
                        transformedFigure.Segments.Add(
                            new RationalQuadraticBezierSegment(
                                TransformPoint(rationalQuadratic.ControlPoint),
                                TransformPoint(rationalQuadratic.Point),
                                rationalQuadratic.Weight,
                                rationalQuadratic.IsSmoothJoin,
                                rationalQuadratic.IsStroked));
                        break;
                    case RationalCubicBezierSegment rationalCubic:
                        transformedFigure.Segments.Add(
                            new RationalCubicBezierSegment(
                                TransformPoint(rationalCubic.ControlPoint1),
                                TransformPoint(rationalCubic.ControlPoint2),
                                TransformPoint(rationalCubic.Point),
                                rationalCubic.Weight1,
                                rationalCubic.Weight2,
                                rationalCubic.IsSmoothJoin,
                                rationalCubic.IsStroked));
                        break;
                    case CubicBezierSegment cubic:
                        transformedFigure.Segments.Add(new CubicBezierSegment(
                            TransformPoint(cubic.ControlPoint1),
                            TransformPoint(cubic.ControlPoint2),
                            TransformPoint(cubic.Point),
                            cubic.IsSmoothJoin,
                            cubic.IsStroked));
                        break;
                    case ArcSegment arc:
                        transformedFigure.Segments.Add(new ArcSegment(
                            TransformPoint(arc.Point),
                            new Vector2(
                                MathF.Abs(arc.Size.X * emScale * scaleX),
                                MathF.Abs(arc.Size.Y * emScale)),
                            arc.RotationAngle,
                            arc.IsLargeArc,
                            arc.SweepDirection,
                            arc.IsSmoothJoin,
                            arc.IsStroked));
                        break;
                }
            }

            transformedOutline.Figures.Add(transformedFigure);
        }

        return transformedOutline;
    }

    private static Brush CreatePositionedColorLayerBrush(
        FontColorLayer layer,
        float emScale,
        Vector2 position)
    {
        if (layer.Brush is null)
        {
            return new SolidColorBrush(layer.Color);
        }

        if (!layer.UsesSvgCoordinates)
        {
            return layer.Brush;
        }

        Vector2 PositionPoint(Vector2 point) => position + point * emScale;
        switch (layer.Brush)
        {
            case SolidColorBrush solid:
                return new SolidColorBrush(solid.Color) { Opacity = solid.Opacity };

            case LinearGradientBrush linear:
                return new LinearGradientBrush(
                    PositionPoint(linear.StartPoint),
                    PositionPoint(linear.EndPoint),
                    linear.Stops)
                {
                    Opacity = linear.Opacity,
                    SpreadMethod = linear.SpreadMethod,
                    ColorInterpolationMode = linear.ColorInterpolationMode
                };

            case RadialGradientBrush radial:
                return new RadialGradientBrush(
                    PositionPoint(radial.Center),
                    PositionPoint(radial.GradientOrigin),
                    radial.RadiusX * emScale,
                    radial.RadiusY * emScale,
                    radial.Stops)
                {
                    Opacity = radial.Opacity,
                    SpreadMethod = radial.SpreadMethod,
                    ColorInterpolationMode = radial.ColorInterpolationMode
                };

            default:
                return layer.Brush;
        }
    }

    private static PathGradientBrush ClonePathGradientBrush(
        PathGradientBrush source,
        Matrix4x4 coordinateTransform)
    {
        PathGradientBrush clone = source.UsesPresetColors
            ? new PathGradientBrush(
                source.BoundaryPoints.Span,
                source.SurroundColors.Span,
                source.Center,
                source.CenterColor,
                source.PresetStops.Span)
            : new PathGradientBrush(
                source.BoundaryPoints.Span,
                source.SurroundColors.Span,
                source.Center,
                source.CenterColor,
                source.BlendStops.Span);
        clone.Opacity = source.Opacity;
        clone.FocusScales = source.FocusScales;
        clone.SpreadMethod = source.SpreadMethod;
        clone.ColorInterpolationMode = source.ColorInterpolationMode;
        clone.CoordinateTransform = coordinateTransform;
        return clone;
    }

    private void EnsureTextVertexCapacity(int additionalCapacity)
    {
        if (additionalCapacity <= 0)
        {
            return;
        }

        int requiredCapacity = _textVerticesList.Count + additionalCapacity;
        _textVerticesList.EnsureCapacity(requiredCapacity);
    }

    // Algorithm: Select shared shader encoding without changing the requested
    // reconstruction kernel. Time/space complexity: O(1), allocation-free.
    internal static Vector2 ResolveImageSamplingCoefficients(
        GpuImageSamplingPath path, TextureSamplingMode sampling, Vector2 coefficients)
    {
        if (path != GpuImageSamplingPath.ExplicitShader) return coefficients;
        if (coefficients.X == -32f)
            return new Vector2(GpuImageSamplingPolicy.ExplicitFantCoefficient, coefficients.Y);
        // Cubic, mipmapped and pre-encoded modes retain their algorithms.
        if (coefficients.X >= -16f &&
            sampling is TextureSamplingMode.Nearest or TextureSamplingMode.Linear)
            return new Vector2(sampling == TextureSamplingMode.Nearest
                ? GpuImageSamplingPolicy.ExplicitNearestCoefficient
                : GpuImageSamplingPolicy.ExplicitLinearCoefficient, 0.5f);
        return coefficients;
    }

    private void CompileTextureCommand(RenderCommand cmd, Matrix4x4 transform)
    {
        if (cmd.Texture == null) return;

        CommitPendingDrawCalls();

        GpuTexture effectiveTexture = ResolveTextureForWorkingSpace(cmd.Texture);

        float commandOpacity = cmd.HasTextureOpacity
            ? cmd.TextureOpacity
            : 1f;
        if (!float.IsFinite(commandOpacity) || commandOpacity is < 0f or > 1f)
        {
            throw new InvalidOperationException(
                "Texture command opacity must be finite and between zero and one.");
        }
        float effectiveOpacity = _activeOpacity * commandOpacity;
        var textureOpacity = cmd.TextureSamplingMode == TextureSamplingMode.Cubic
            ? -effectiveOpacity
            : effectiveOpacity;
        var isPremultiplied = effectiveTexture.AlphaMode == GpuTextureAlphaMode.Premultiplied;
        var premultipliedOpacityScale = isPremultiplied ? effectiveOpacity : 1f;
        var color = new Vector4(
            premultipliedOpacityScale,
            isPremultiplied ? 1f : 0f,
            premultipliedOpacityScale,
            textureOpacity);
        var cubicCoefficients = cmd.HasTextureCubicCoefficients &&
            float.IsFinite(cmd.TextureCubicCoefficients.X) &&
            float.IsFinite(cmd.TextureCubicCoefficients.Y)
                ? cmd.TextureCubicCoefficients
                : new Vector2(0f, 0.5f);
        cubicCoefficients = ResolveImageSamplingCoefficients(
            _imageSamplingPath, cmd.TextureSamplingMode, cubicCoefficients);
        // Texture.wgsl reads the address modes of an ordinary image (patch kind 0) from the blend mode and patch opacity
        // attributes, which only fixed-color and atlas patches use for what their names say.
        var addressModeU = (float)cmd.TextureAddressModeU;
        var addressModeV = (float)cmd.TextureAddressModeV;
        var indexStart = _textureIndicesList.Count;
        var patches = cmd.TexturePatches;
        var patchCount = patches?.Length ?? 1;
        _textureVerticesList.EnsureCapacity(_textureVerticesList.Count + patchCount * 4);
        _textureIndicesList.EnsureCapacity(_textureIndicesList.Count + patchCount * 6);

        if (patches == null)
        {
            AppendTextureQuad(
                effectiveTexture,
                cmd.SrcRect,
                cmd.Rect,
                color,
                patchKind: 0f,
                cubicCoefficients,
                transform,
                default,
                hasDestinationTransform: false,
                colorBlendMode: addressModeU,
                patchOpacity: addressModeV,
                cmd.SnapTextureToPixels,
                hasExplicitDestination: cmd.HasTextureDestinationQuad,
                destination0: cmd.TextureDestination0,
                destination1: cmd.TextureDestination1,
                destination2: cmd.TextureDestination2,
                destination3: cmd.TextureDestination3,
                projectiveWeights: cmd.TextureDestinationProjectiveWeights);
        }
        else
        {
            for (var patchIndex = 0; patchIndex < patches.Length; patchIndex++)
            {
                var patch = patches[patchIndex];
                if (patch.Kind == TexturePatchKind.FixedColor)
                {
                    var patchWorkingColor = ConvertColorToWorkingSpace(patch.Color);
                    var alpha = patchWorkingColor.W * _activeOpacity;
                    var fixedColor = isPremultiplied
                        ? new Vector4(
                            patchWorkingColor.X * alpha,
                            patchWorkingColor.Y * alpha,
                            patchWorkingColor.Z * alpha,
                            alpha)
                        : new Vector4(patchWorkingColor.X, patchWorkingColor.Y, patchWorkingColor.Z, alpha);
                    AppendTextureQuad(
                        effectiveTexture,
                        default,
                        patch.Destination,
                        fixedColor,
                        isPremultiplied ? 2f : 1f,
                        cubicCoefficients,
                        transform,
                        default,
                        hasDestinationTransform: false,
                        colorBlendMode: 0f,
                        patchOpacity: 1f,
                        cmd.SnapTextureToPixels);
                }
                else if (patch.Kind == TexturePatchKind.AtlasColor)
                {
                    var patchWorkingColor = ConvertColorToWorkingSpace(patch.Color);
                    var alpha = patchWorkingColor.W;
                    var atlasColor = new Vector4(
                        patchWorkingColor.X * alpha,
                        patchWorkingColor.Y * alpha,
                        patchWorkingColor.Z * alpha,
                        alpha);
                    AppendTextureQuad(
                        effectiveTexture,
                        patch.Source,
                        patch.Destination,
                        atlasColor,
                        isPremultiplied ? 4f : 3f,
                        cubicCoefficients,
                        transform,
                        patch.DestinationTransform,
                        patch.HasDestinationTransform,
                        (float)patch.ColorBlendMode,
                        cmd.TextureSamplingMode == TextureSamplingMode.Cubic
                            ? -_activeOpacity
                            : _activeOpacity,
                        cmd.SnapTextureToPixels);
                }
                else
                {
                    AppendTextureQuad(
                        effectiveTexture,
                        patch.Source,
                        patch.Destination,
                        color,
                        patchKind: 0f,
                        cubicCoefficients,
                        transform,
                        patch.DestinationTransform,
                        patch.HasDestinationTransform,
                        colorBlendMode: addressModeU,
                        patchOpacity: addressModeV,
                        cmd.SnapTextureToPixels);
                }
            }
        }

        var indexCount = _textureIndicesList.Count - indexStart;
        if (indexCount == 0)
        {
            return;
        }

        var drawCall = new CompositorDrawCall
        {
            Type = DrawCallType.Texture,
            IndexStart = (uint)indexStart,
            IndexCount = (uint)indexCount,
            Texture = effectiveTexture,
            ClipRect = _activeClipRect,
            MaskTexture = _maskStack.Count > 0 ? _maskStack.Peek().Texture : null,
            MaskBindGroupOverride = GetActiveMaskBindGroupOverride(),
            BlendMode = _activeBlendMode,
            TextureSamplingMode = cmd.TextureSamplingMode,
            TextureMaxAnisotropy = cmd.TextureMaxAnisotropy,
            TextureAddressModeU = cmd.TextureAddressModeU,
            TextureAddressModeV = cmd.TextureAddressModeV,
            TextureAlphaMode = effectiveTexture.AlphaMode,
            RasterOperation = cmd.RasterOperation
        };
        AppendOrMergeTextureDrawCall(drawCall);
    }

    private void AppendOrMergeTextureDrawCall(in CompositorDrawCall drawCall)
    {
        if (_drawCalls.Count != 0 &&
            (_activeIncrementalScenePageDrawCallStart < 0 ||
                _drawCalls.Count > _activeIncrementalScenePageDrawCallStart))
        {
            ref CompositorDrawCall previous = ref
                CollectionsMarshal.AsSpan(_drawCalls)[_drawCalls.Count - 1];
            if (TryMergeTextureDrawCall(ref previous, drawCall))
            {
                return;
            }
        }

        _drawCalls.Add(drawCall);
    }

    private static bool TryMergeTextureDrawCall(
        ref CompositorDrawCall previous,
        in CompositorDrawCall current)
    {
        if (previous.Type != DrawCallType.Texture ||
            current.Type != DrawCallType.Texture ||
            previous.IndexStart + previous.IndexCount != current.IndexStart ||
            !ReferenceEquals(previous.Texture, current.Texture) ||
            previous.ClipRect != current.ClipRect ||
            !ReferenceEquals(previous.MaskTexture, current.MaskTexture) ||
            previous.MaskBindGroupOverride != current.MaskBindGroupOverride ||
            previous.BlendMode != current.BlendMode ||
            previous.TextureSamplingMode != current.TextureSamplingMode ||
            previous.TextureMaxAnisotropy != current.TextureMaxAnisotropy ||
            previous.TextureAddressModeU != current.TextureAddressModeU ||
            previous.TextureAddressModeV != current.TextureAddressModeV ||
            previous.TextureAlphaMode != current.TextureAlphaMode ||
            previous.RasterOperation != current.RasterOperation ||
            previous.HasImageEffect || current.HasImageEffect)
        {
            return false;
        }

        previous.IndexCount += current.IndexCount;
        return true;
    }

    private void AppendTextureQuad(
        GpuTexture texture,
        Rect source,
        Rect destination,
        Vector4 color,
        float patchKind,
        Vector2 cubicCoefficients,
        Matrix4x4 transform,
        Matrix3x2 destinationTransform,
        bool hasDestinationTransform,
        float colorBlendMode,
        float patchOpacity,
        bool snapToPixels,
        bool hasExplicitDestination = false,
        Vector2 destination0 = default,
        Vector2 destination1 = default,
        Vector2 destination2 = default,
        Vector2 destination3 = default,
        Vector4 projectiveWeights = default)
    {
        Vector2 v0;
        Vector2 v1;
        Vector2 v2;
        Vector2 v3;
        if (hasExplicitDestination)
        {
            v0 = destination0;
            v1 = destination1;
            v2 = destination2;
            v3 = destination3;
        }
        else
        {
            var r = destination;
            v0 = new Vector2(r.X, r.Y);
            v1 = new Vector2(r.X + r.Width, r.Y);
            v2 = new Vector2(r.X + r.Width, r.Y + r.Height);
            v3 = new Vector2(r.X, r.Y + r.Height);
        }
        if (hasDestinationTransform)
        {
            v0 = Vector2.Transform(v0, destinationTransform);
            v1 = Vector2.Transform(v1, destinationTransform);
            v2 = Vector2.Transform(v2, destinationTransform);
            v3 = Vector2.Transform(v3, destinationTransform);
        }

        v0 = Vector2.Transform(v0, transform);
        v1 = Vector2.Transform(v1, transform);
        v2 = Vector2.Transform(v2, transform);
        v3 = Vector2.Transform(v3, transform);
        if (snapToPixels)
        {
            float dpiScale = _currentDpiScale > 0f
                ? _currentDpiScale
                : 1f;
            v0 = SnapTexturePoint(v0, dpiScale);
            v1 = SnapTexturePoint(v1, dpiScale);
            v2 = SnapTexturePoint(v2, dpiScale);
            v3 = SnapTexturePoint(v3, dpiScale);
        }

        Vector2 uv0, uv1, uv2, uv3;
        if ((patchKind == 0f || patchKind >= 3f) && source.Width > 0f && source.Height > 0f)
        {
            float texW = texture.Width;
            float texH = texture.Height;
            float l = source.X / texW;
            float t = source.Y / texH;
            float right = (source.X + source.Width) / texW;
            float b = (source.Y + source.Height) / texH;

            uv0 = new Vector2(l, t);
            uv1 = new Vector2(right, t);
            uv2 = new Vector2(right, b);
            uv3 = new Vector2(l, b);
        }
        else
        {
            uv0 = new Vector2(0f, 0f);
            uv1 = new Vector2(1f, 0f);
            uv2 = new Vector2(1f, 1f);
            uv3 = new Vector2(0f, 1f);
        }

        if (_activeClipRect.HasValue && !_useGpuTransformsActive)
        {
            float minX = MathF.Min(MathF.Min(v0.X, v1.X), MathF.Min(v2.X, v3.X));
            float maxX = MathF.Max(MathF.Max(v0.X, v1.X), MathF.Max(v2.X, v3.X));
            float minY = MathF.Min(MathF.Min(v0.Y, v1.Y), MathF.Min(v2.Y, v3.Y));
            float maxY = MathF.Max(MathF.Max(v0.Y, v1.Y), MathF.Max(v2.Y, v3.Y));

            float clipLeft = _activeClipRect.Value.X;
            float clipTop = _activeClipRect.Value.Y;
            float clipRight = clipLeft + _activeClipRect.Value.Width;
            float clipBottom = clipTop + _activeClipRect.Value.Height;

            if (maxX <= clipLeft || minX >= clipRight || maxY <= clipTop || minY >= clipBottom)
            {
                return;
            }

            if (!hasExplicitDestination &&
                !QuadClipper.TryClipAxisAlignedQuad(
                    _activeClipRect.Value,
                    ref v0,
                    ref v1,
                    ref v2,
                    ref v3,
                    ref uv0,
                    ref uv1,
                    ref uv2,
                    ref uv3))
            {
                return;
            }
        }

        uint idxStart = (uint)_textureVerticesList.Count;
        int originalVertexCount = _textureVerticesList.Count;
        CollectionsMarshal.SetCount(_textureVerticesList, originalVertexCount + 4);
        var vertexSpan = CollectionsMarshal.AsSpan(_textureVerticesList).Slice(originalVertexCount, 4);

        Vector4 q = hasExplicitDestination
            ? projectiveWeights
            : Vector4.One;

        vertexSpan[0] = new VectorVertex(
            v0, color, uv0, patchKind, cubicCoefficients, colorBlendMode, patchOpacity, q.X);
        vertexSpan[1] = new VectorVertex(
            v1, color, uv1, patchKind, cubicCoefficients, colorBlendMode, patchOpacity, q.Y);
        vertexSpan[2] = new VectorVertex(
            v2, color, uv2, patchKind, cubicCoefficients, colorBlendMode, patchOpacity, q.Z);
        vertexSpan[3] = new VectorVertex(
            v3, color, uv3, patchKind, cubicCoefficients, colorBlendMode, patchOpacity, q.W);

        int originalIndexCount = _textureIndicesList.Count;
        CollectionsMarshal.SetCount(_textureIndicesList, originalIndexCount + 6);
        var indexSpan = CollectionsMarshal.AsSpan(_textureIndicesList).Slice(originalIndexCount, 6);

        indexSpan[0] = idxStart;
        indexSpan[1] = idxStart + 1;
        indexSpan[2] = idxStart + 2;
        indexSpan[3] = idxStart;
        indexSpan[4] = idxStart + 2;
        indexSpan[5] = idxStart + 3;
    }

    private static Vector2 SnapTexturePoint(Vector2 value, float dpiScale) =>
        TexturePaintMapping.SnapPoint(value, dpiScale);

    internal Sampler* GetTextureSampler(
        TextureSamplingMode samplingMode,
        byte maxAnisotropy = 1,
        TextureAddressMode addressModeU = TextureAddressMode.Clamp,
        TextureAddressMode addressModeV = TextureAddressMode.Clamp)
    {
        if ((uint)addressModeU > (uint)TextureAddressMode.MirrorRepeat ||
            (uint)addressModeV > (uint)TextureAddressMode.MirrorRepeat)
        {
            throw new ArgumentOutOfRangeException(nameof(addressModeU));
        }
        if (addressModeU != TextureAddressMode.Clamp ||
            addressModeV != TextureAddressMode.Clamp)
        {
            return GetAddressedTextureSampler(
                samplingMode,
                maxAnisotropy,
                addressModeU,
                addressModeV);
        }

        if (samplingMode == TextureSamplingMode.LinearMipmap && maxAnisotropy > 1)
        {
            return GetAnisotropicTextureSampler(maxAnisotropy);
        }

        return samplingMode switch
        {
            TextureSamplingMode.Nearest when _nearestTextureSampler != null =>
                _nearestTextureSampler,
            TextureSamplingMode.LinearMipmap when _mipmapTextureSampler != null =>
                _mipmapTextureSampler,
            TextureSamplingMode.MagLinearMinLinearMipNearest or
            TextureSamplingMode.MagLinearMinNearestMipLinear or
            TextureSamplingMode.MagLinearMinNearestMipNearest or
            TextureSamplingMode.MagNearestMinLinearMipLinear or
            TextureSamplingMode.MagNearestMinLinearMipNearest or
            TextureSamplingMode.MagNearestMinNearestMipLinear =>
                GetFilteredTextureSampler(samplingMode),
            _ => _atlasSampler
        };
    }

    private readonly record struct TextureSamplerKey(
        TextureSamplingMode SamplingMode,
        byte MaxAnisotropy,
        TextureAddressMode AddressModeU,
        TextureAddressMode AddressModeV);

    private Sampler* GetAddressedTextureSampler(
        TextureSamplingMode samplingMode,
        byte requestedMaxAnisotropy,
        TextureAddressMode addressModeU,
        TextureAddressMode addressModeV)
    {
        byte maxAnisotropy = samplingMode == TextureSamplingMode.LinearMipmap
            ? (byte)Math.Clamp((int)requestedMaxAnisotropy, 1, 16)
            : (byte)1;
        var key = new TextureSamplerKey(
            samplingMode,
            maxAnisotropy,
            addressModeU,
            addressModeV);
        lock (_addressedTextureSamplers)
        {
            if (_addressedTextureSamplers.TryGetValue(key, out nint existing))
            {
                return (Sampler*)existing;
            }

            bool magLinear = samplingMode is not TextureSamplingMode.Nearest and
                not TextureSamplingMode.MagNearestMinLinearMipLinear and
                not TextureSamplingMode.MagNearestMinLinearMipNearest and
                not TextureSamplingMode.MagNearestMinNearestMipLinear;
            bool minLinear = samplingMode is not TextureSamplingMode.Nearest and
                not TextureSamplingMode.MagLinearMinNearestMipLinear and
                not TextureSamplingMode.MagLinearMinNearestMipNearest and
                not TextureSamplingMode.MagNearestMinNearestMipLinear;
            bool mipLinear = samplingMode is TextureSamplingMode.LinearMipmap or
                TextureSamplingMode.MagLinearMinNearestMipLinear or
                TextureSamplingMode.MagNearestMinLinearMipLinear or
                TextureSamplingMode.MagNearestMinNearestMipLinear;
            var descriptor = new SamplerDescriptor
            {
                AddressModeU = MapAddressMode(addressModeU),
                AddressModeV = MapAddressMode(addressModeV),
                AddressModeW = AddressMode.ClampToEdge,
                MagFilter = magLinear ? FilterMode.Linear : FilterMode.Nearest,
                MinFilter = minLinear ? FilterMode.Linear : FilterMode.Nearest,
                MipmapFilter = mipLinear
                    ? MipmapFilterMode.Linear
                    : MipmapFilterMode.Nearest,
                LodMaxClamp = samplingMode is TextureSamplingMode.Linear or
                    TextureSamplingMode.Nearest or TextureSamplingMode.Cubic
                    ? 0f
                    : 32f,
                LodMinClamp = 0f,
                MaxAnisotropy = maxAnisotropy
            };
            Sampler* sampler = _context.Api.DeviceCreateSampler(
                _context.Device,
                &descriptor);
            _addressedTextureSamplers.Add(key, (nint)sampler);
            return sampler;
        }
    }

    private static AddressMode MapAddressMode(TextureAddressMode mode) =>
        mode switch
        {
            TextureAddressMode.Clamp => AddressMode.ClampToEdge,
            TextureAddressMode.Repeat => AddressMode.Repeat,
            TextureAddressMode.MirrorRepeat => AddressMode.MirrorRepeat,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

    private Sampler* GetFilteredTextureSampler(TextureSamplingMode mode)
    {
        lock (_filteredTextureSamplers)
        {
            if (_filteredTextureSamplers.TryGetValue(mode, out nint existing))
                return (Sampler*)existing;

            bool magLinear = mode is
                TextureSamplingMode.MagLinearMinLinearMipNearest or
                TextureSamplingMode.MagLinearMinNearestMipLinear or
                TextureSamplingMode.MagLinearMinNearestMipNearest;
            bool minLinear = mode is
                TextureSamplingMode.MagLinearMinLinearMipNearest or
                TextureSamplingMode.MagNearestMinLinearMipLinear or
                TextureSamplingMode.MagNearestMinLinearMipNearest;
            bool mipLinear = mode is
                TextureSamplingMode.MagLinearMinNearestMipLinear or
                TextureSamplingMode.MagNearestMinLinearMipLinear or
                TextureSamplingMode.MagNearestMinNearestMipLinear;
            var descriptor = new SamplerDescriptor
            {
                AddressModeU = AddressMode.ClampToEdge,
                AddressModeV = AddressMode.ClampToEdge,
                AddressModeW = AddressMode.ClampToEdge,
                MagFilter = magLinear ? FilterMode.Linear : FilterMode.Nearest,
                MinFilter = minLinear ? FilterMode.Linear : FilterMode.Nearest,
                MipmapFilter = mipLinear
                    ? MipmapFilterMode.Linear
                    : MipmapFilterMode.Nearest,
                LodMaxClamp = 32f,
                LodMinClamp = 0f,
                MaxAnisotropy = 1
            };
            Sampler* sampler = _context.Api.DeviceCreateSampler(
                _context.Device,
                &descriptor);
            _filteredTextureSamplers.Add(mode, (nint)sampler);
            return sampler;
        }
    }

    private Sampler* GetAnisotropicTextureSampler(byte requestedMaxAnisotropy)
    {
        var maxAnisotropy = (byte)Math.Clamp((int)requestedMaxAnisotropy, 2, 16);
        lock (_anisotropicTextureSamplers)
        {
            if (_anisotropicTextureSamplers.TryGetValue(maxAnisotropy, out var existing))
            {
                return (Sampler*)existing;
            }

            var descriptor = new SamplerDescriptor
            {
                AddressModeU = AddressMode.ClampToEdge,
                AddressModeV = AddressMode.ClampToEdge,
                AddressModeW = AddressMode.ClampToEdge,
                MagFilter = FilterMode.Linear,
                MinFilter = FilterMode.Linear,
                MipmapFilter = MipmapFilterMode.Linear,
                LodMaxClamp = 32f,
                LodMinClamp = 0f,
                MaxAnisotropy = maxAnisotropy
            };
            var sampler = _context.Api.DeviceCreateSampler(_context.Device, &descriptor);
            _anisotropicTextureSamplers.Add(maxAnisotropy, (nint)sampler);
            return sampler;
        }
    }

    private void CommitPendingVectorDrawCall()
    {
        CommitPendingVectorDrawCall(isSolidRect: false, isSolidRounded: false);
    }

    private void CommitPendingSolidRectDrawCall()
    {
        CommitPendingVectorDrawCall(isSolidRect: true, isSolidRounded: false);
    }

    private void CommitPendingSolidRoundedDrawCall()
    {
        CommitPendingVectorDrawCall(isSolidRect: false, isSolidRounded: true);
    }

    private void CommitPendingVectorDrawCall(bool isSolidRect, bool isSolidRounded)
    {
        uint vecCount = (uint)_vectorIndicesList.Count - _pendingVectorStart;
        if (vecCount > 0)
        {
            _drawCalls.Add(new CompositorDrawCall
            {
                Type = DrawCallType.Vector,
                IsSolidRect = isSolidRect,
                IsSolidRounded = isSolidRounded,
                IndexStart = _pendingVectorStart,
                IndexCount = vecCount,
                ClipRect = _activeClipRect,
                MaskTexture = _maskStack.Count > 0 ? _maskStack.Peek().Texture : null,
                MaskBindGroupOverride = GetActiveMaskBindGroupOverride(),
                BlendMode = _activeBlendMode
            });
            _pendingVectorStart = (uint)_vectorIndicesList.Count;
        }
    }

    private void CommitPendingTextDrawCall()
    {
        uint textCount = (uint)_textVerticesList.Count - _pendingTextStart;
        if (textCount > 0)
        {
            _drawCalls.Add(new CompositorDrawCall
            {
                Type = DrawCallType.Text,
                IndexStart = _pendingTextStart,
                IndexCount = textCount,
                ClipRect = _activeClipRect,
                MaskTexture = _maskStack.Count > 0 ? _maskStack.Peek().Texture : null,
                MaskBindGroupOverride = GetActiveMaskBindGroupOverride(),
                BlendMode = _activeBlendMode
            });
            _pendingTextStart = (uint)_textVerticesList.Count;
        }
    }

    private void SwitchBatch(BatchType nextType)
    {
        if (_currentBatchType == nextType) return;

        if (_currentBatchType == BatchType.Vector)
        {
            CommitPendingVectorDrawCall();
        }
        else if (_currentBatchType == BatchType.SolidRect)
        {
            CommitPendingSolidRectDrawCall();
        }
        else if (_currentBatchType == BatchType.SolidRounded)
        {
            CommitPendingSolidRoundedDrawCall();
        }
        else if (_currentBatchType == BatchType.Text)
        {
            CommitPendingTextDrawCall();
        }

        _currentBatchType = nextType;
    }

    private void CommitPendingDrawCalls()
    {
        if (_currentBatchType == BatchType.Vector)
        {
            CommitPendingVectorDrawCall();
        }
        else if (_currentBatchType == BatchType.SolidRect)
        {
            CommitPendingSolidRectDrawCall();
        }
        else if (_currentBatchType == BatchType.SolidRounded)
        {
            CommitPendingSolidRoundedDrawCall();
        }
        else if (_currentBatchType == BatchType.Text)
        {
            CommitPendingTextDrawCall();
        }
        else
        {
            CommitPendingVectorDrawCall();
            CommitPendingTextDrawCall();
        }
        _currentBatchType = BatchType.None;
    }

    private void EnsureSceneStateBufferCapacity()
    {
        bool vectorStateResized = EnsureBufferSize(
            ref _brushesStorageBuffer,
            checked(
                (ulong)Math.Max(1, _activeBrushes.Count) *
                (uint)Marshal.SizeOf<GpuBrush>()),
            BufferUsage.Storage,
            "Compositor Brushes Resize Storage Buffer");
        vectorStateResized |= EnsureBufferSize(
            ref _gradientStopsStorageBuffer,
            checked(
                (ulong)Math.Max(1, _activeGradientStops.Count) *
                (uint)Marshal.SizeOf<GpuGradientStop>()),
            BufferUsage.Storage,
            "Compositor Gradient Stops Resize Storage Buffer");
        bool textStateResized = EnsureBufferSize(
            ref _textStylesStorageBuffer,
            checked(
                (ulong)Math.Max(1, _activeTextStyles.Count) *
                (uint)Marshal.SizeOf<GpuTextStyle>()),
            BufferUsage.Storage,
            "Compositor Text Styles Resize Storage Buffer");
        if (vectorStateResized || textStateResized)
        {
            // A WebGPU bind group captures a concrete buffer and exposed range.
            // Growing any scene-state buffer therefore requires replacement
            // bind groups before the next pass.
            InvalidateMaskRenderTextSceneStateBindGroups();
            RecreateVectorUniformBindGroups();
        }
    }

    private void InvalidateMaskRenderTextSceneStateBindGroups()
    {
        foreach (MaskRenderResource resource in
                 _maskRenderResources.Values)
        {
            if (resource.TextUniformBindGroupPtr == 0)
                continue;

            QueueBindGroupRelease(
                resource.TextUniformBindGroupPtr);
            resource.TextUniformBindGroupPtr = 0;
        }
    }

    private bool EnsureBufferSize(
        ref GpuBuffer buffer,
        ulong requiredSize,
        BufferUsage usage,
        string? label = null)
    {
        if ((ulong)buffer.Size >= requiredSize) return false;

        string resolvedLabel = label ??
            (usage == BufferUsage.Vertex
                ? "Vector/Text Resize Vertex Buffer"
                : "Vector/Text Resize Index Buffer");
        uint newSize = CalculateBufferGrowth(
            buffer.Size,
            requiredSize,
            _context.MaxBufferSize,
            resolvedLabel);
        var replacement =
            new GpuBuffer(_context, newSize, usage | BufferUsage.CopyDst, resolvedLabel);
        GpuBuffer previous = buffer;
        buffer = replacement;
        previous.Dispose();
        return true;
    }

    internal static uint CalculateBufferGrowth(
        uint currentSize,
        ulong requiredSize,
        ulong maxBufferSize,
        string label)
    {
        ulong effectiveLimit = Math.Min(
            maxBufferSize,
            uint.MaxValue & ~3UL);
        if (requiredSize > effectiveLimit)
        {
            throw new InvalidOperationException(
                $"GPU buffer '{label}' requires {requiredSize} bytes, exceeding the device maximum of {effectiveLimit} bytes.");
        }

        ulong doubled = currentSize > effectiveLimit / 2UL
            ? effectiveLimit
            : (ulong)currentSize * 2UL;
        ulong capacity = Math.Max(requiredSize, doubled);
        return checked((uint)Math.Min(capacity, effectiveLimit));
    }

    private CommandEncoder* CreateCommandEncoder(ReadOnlySpan<byte> label)
    {
        fixed (byte* labelPointer = label)
        {
            var descriptor = new CommandEncoderDescriptor { Label = labelPointer };
            return _context.Api.DeviceCreateCommandEncoder(_context.Device, &descriptor);
        }
    }

    private CommandBuffer* FinishCommandEncoder(
        CommandEncoder* encoder,
        ReadOnlySpan<byte> label)
    {
        fixed (byte* labelPointer = label)
        {
            var descriptor = new CommandBufferDescriptor { Label = labelPointer };
            return _context.Api.CommandEncoderFinish(encoder, &descriptor);
        }
    }

    private void PrepareWavefrontComposite(
        uint logicalWidth,
        uint logicalHeight,
        uint renderWidth,
        uint renderHeight)
    {
        if (_wavefrontColorTexture == null ||
            _wavefrontColorTexture.Width != renderWidth ||
            _wavefrontColorTexture.Height != renderHeight)
        {
            _wavefrontColorTexture?.Dispose();
            _wavefrontColorTexture = new GpuTexture(
                _context,
                renderWidth,
                renderHeight,
                RenderFormat,
                TextureUsage.RenderAttachment |
                TextureUsage.TextureBinding |
                TextureUsage.StorageBinding |
                TextureUsage.CopySrc,
                "Wavefront Intermediate Color Texture",
                alphaMode: GpuTextureAlphaMode.Premultiplied);

            if (_wavefrontTextureBindGroup != null)
            {
                QueueBindGroupRelease((nint)_wavefrontTextureBindGroup);
                _wavefrontTextureBindGroup = null;
            }
        }

        _wavefrontQuadVertexBuffer ??= new GpuBuffer(
            _context,
            (uint)(4 * Marshal.SizeOf<VectorVertex>()),
            BufferUsage.Vertex | BufferUsage.CopyDst,
            "Wavefront Quad Vertex Buffer");

        Span<VectorVertex> vertices = stackalloc VectorVertex[4];
        var color = Vector4.One;
        vertices[0] = new VectorVertex(new Vector2(0f, 0f), color, new Vector2(0f, 0f));
        vertices[1] = new VectorVertex(new Vector2(logicalWidth, 0f), color, new Vector2(1f, 0f));
        vertices[2] = new VectorVertex(new Vector2(logicalWidth, logicalHeight), color, new Vector2(1f, 1f));
        vertices[3] = new VectorVertex(new Vector2(0f, logicalHeight), color, new Vector2(0f, 1f));

        _wavefrontQuadVertexBuffer.Write(vertices);

        if (_wavefrontQuadIndexBuffer == null)
        {
            _wavefrontQuadIndexBuffer = new GpuBuffer(
                _context,
                6u * sizeof(uint),
                BufferUsage.Index | BufferUsage.CopyDst,
                "Wavefront Quad Index Buffer");
            ReadOnlySpan<uint> indices = [0, 1, 2, 0, 2, 3];
            _wavefrontQuadIndexBuffer.Write(indices);
        }

        if (_wavefrontTextureBindGroup == null ||
            _wavefrontTextureBindGroupGeneration != _wavefrontColorTexture.ViewGeneration)
        {
            if (_wavefrontTextureBindGroup != null)
            {
                QueueBindGroupRelease((nint)_wavefrontTextureBindGroup);
            }

            var entries = stackalloc BindGroupEntry[2];
            entries[0] = new BindGroupEntry { Binding = 0, Sampler = _atlasSampler };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = _wavefrontColorTexture.ViewPtr };
            var descriptor = new BindGroupDescriptor
            {
                Layout = _textureBindGroupLayoutOffscreen,
                EntryCount = 2,
                Entries = entries
            };
            _wavefrontTextureBindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &descriptor);
            _wavefrontTextureBindGroupGeneration = _wavefrontColorTexture.ViewGeneration;
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;

        lock (_context.RenderLock)
        {
            ReleaseCompiledRenderBundle();
            _wavefrontEngine?.Dispose();
            _wavefrontEngine = null;
            _wavefrontColorTexture?.Dispose();
            _wavefrontColorTexture = null;
            _wavefrontQuadVertexBuffer?.Dispose();
            _wavefrontQuadVertexBuffer = null;
            _wavefrontQuadIndexBuffer?.Dispose();
            _wavefrontQuadIndexBuffer = null;
            if (_wavefrontTextureBindGroup != null)
            {
                QueueBindGroupRelease((nint)_wavefrontTextureBindGroup);
                _wavefrontTextureBindGroup = null;
            }

            ReleaseMsaaResources();
            _rasterPresentationTexture?.Dispose();
            _rasterPresentationTexture = null;
            DisposeColorManagementResources();
            DisposeRetainedPresentationResources();
            DisposeAutoLayerCache();
            DisposeParallelBanding();
            DisposeChangedAreaResources();

            _uniformBuffer.Dispose();
            _brushesStorageBuffer.Dispose();
            _textStylesStorageBuffer.Dispose();
            DisposeHintedGlyphPaintResources();
            _gradientStopsStorageBuffer.Dispose();
            _vectorVertexBuffer.Dispose();
            _vectorIndexBuffer.Dispose();
            _textVertexBuffer.Dispose();
            _textureVertexBuffer.Dispose();
            _textureIndexBuffer.Dispose();
            _lastHitTestDeviceIndex?.Dispose();
            ReleaseReusableHitTestIndex();
            _hitTestCacheBuilder.Dispose();
            _lastHitTestDeviceIndex = null;
            _lastHitTestIndex = null;
            ClearDeferredHitTestSnapshot();

            _atlas.Dispose();
            _pathAtlas.Dispose();
            ReleaseAllRetainedResources();
            DisposeOwnedShaderTargets();

            lock (_registeredExtensions)
            {
                var extensionCount = _registeredExtensions.Count;
                for (var extensionIndex = 0; extensionIndex < extensionCount; extensionIndex++)
                {
                    var ext = _registeredExtensions[extensionIndex];
                    if (ext is IDisposable disposable)
                    {
                        disposable.Dispose();
                    }
                }
            }

            if (!_context.IsDisposed)
            {
                if (_pathAtlasBindGroup != null) _context.QueueBindGroupDisposal((IntPtr)_pathAtlasBindGroup);
                if (_pathAtlasBindGroupOffscreen != null &&
                    _pathAtlasBindGroupOffscreen != _pathAtlasBindGroup)
                    _context.QueueBindGroupDisposal((IntPtr)_pathAtlasBindGroupOffscreen);
            }
            _selectedPipelines.Clear();
            _roundedRectanglePaths.Clear();
            _pipelineCache.Dispose();
            _compute.Dispose();
            _retainedGlyphPipelineLayoutLease.Dispose();
            _texturePipelineLayoutLease.Dispose();
            _textPipelineLayoutLease.Dispose();
            _vectorPipelineLayoutLease.Dispose();
            _retainedGlyphBindGroupLayoutLease.Dispose();
            _maskBindGroupLayoutLease.Dispose();
            _textureBindGroupLayoutLease.Dispose();
            _atlasBindGroupLayoutLease.Dispose();
            _pathAtlasBindGroupLayoutLease.Dispose();
            _textureUniformBindGroupLayoutLease.Dispose();
            _textUniformBindGroupLayoutLease.Dispose();
            _vectorUniformBindGroupLayoutLease.Dispose();
            var effectTextureEnumerator = _effectTextures.Values.GetEnumerator();
            while (effectTextureEnumerator.MoveNext())
            {
                effectTextureEnumerator.Current.Dispose();
            }
            _effectTextures.Clear();

            var allocatedLayerTextureEnumerator = _allocatedLayerTextures.GetEnumerator();
            while (allocatedLayerTextureEnumerator.MoveNext())
            {
                var entry = allocatedLayerTextureEnumerator.Current;
                if (ReferenceEquals(entry.Key.LayerTexture, entry.Value))
                {
                    entry.Key.LayerTexture = null;
                }

                entry.Value.Dispose();
            }
            _allocatedLayerTextures.Clear();
            _activeLayerTextureOwners.Clear();
            _incrementalScenePages.Clear();
            _incrementalScenePageKeysByVisual.Clear();
            _incrementalScenePageAdmissions.Clear();
            _incrementalScenePageBytes = 0;
            ClearIncrementalUploadShadows();

            if (!_context.IsDisposed)
            {
                if (_atlasSampler != null) _context.QueueSamplerDisposal((IntPtr)_atlasSampler);
                if (_nearestTextureSampler != null) _context.QueueSamplerDisposal((IntPtr)_nearestTextureSampler);
                if (_mipmapTextureSampler != null) _context.QueueSamplerDisposal((IntPtr)_mipmapTextureSampler);
                foreach (var sampler in _anisotropicTextureSamplers.Values)
                {
                    _context.QueueSamplerDisposal(sampler);
                }
                _anisotropicTextureSamplers.Clear();
                foreach (var sampler in _filteredTextureSamplers.Values)
                {
                    _context.QueueSamplerDisposal(sampler);
                }
                _filteredTextureSamplers.Clear();
                foreach (var sampler in _addressedTextureSamplers.Values)
                {
                    _context.QueueSamplerDisposal(sampler);
                }
                _addressedTextureSamplers.Clear();

                if (_vectorUniformBindGroup != null) _context.QueueBindGroupDisposal((IntPtr)_vectorUniformBindGroup);
                if (_vectorUniformBindGroupOffscreen != null &&
                    _vectorUniformBindGroupOffscreen != _vectorUniformBindGroup)
                    _context.QueueBindGroupDisposal((IntPtr)_vectorUniformBindGroupOffscreen);
                if (_textUniformBindGroup != null) _context.QueueBindGroupDisposal((IntPtr)_textUniformBindGroup);
                if (_textUniformBindGroupOffscreen != null &&
                    _textUniformBindGroupOffscreen != _textUniformBindGroup)
                    _context.QueueBindGroupDisposal((IntPtr)_textUniformBindGroupOffscreen);
                if (_textureUniformBindGroup != null) _context.QueueBindGroupDisposal((IntPtr)_textureUniformBindGroup);
                if (_textureUniformBindGroupOffscreen != null &&
                    _textureUniformBindGroupOffscreen != _textureUniformBindGroup)
                    _context.QueueBindGroupDisposal((IntPtr)_textureUniformBindGroupOffscreen);

                if (_advancedBlendPipelineLayout != null) _context.QueuePipelineLayoutDisposal((IntPtr)_advancedBlendPipelineLayout);
                if (_advancedBlendBindGroupLayout != null) _context.QueueBindGroupLayoutDisposal((IntPtr)_advancedBlendBindGroupLayout);
                for (int i = 0; i < _advancedBlendPassResources.Count; i++)
                {
                    var resource = _advancedBlendPassResources[i];
                    if (resource.TextureUniformBindGroupPtr != 0)
                    {
                        _context.QueueBindGroupDisposal((IntPtr)resource.TextureUniformBindGroupPtr);
                    }
                    QueueBindGroupRelease(resource.HintedGlyphPaintUniformBindGroupPtr);
                }

                if (_atlasBindGroup != null) _context.QueueBindGroupDisposal((IntPtr)_atlasBindGroup);
                if (_atlasBindGroupOffscreen != null &&
                    _atlasBindGroupOffscreen != _atlasBindGroup)
                    _context.QueueBindGroupDisposal((IntPtr)_atlasBindGroupOffscreen);
                if (_chartLineBindGroupLayout != null) _context.QueueBindGroupLayoutDisposal((IntPtr)_chartLineBindGroupLayout);
                if (_chartScatterBindGroupLayout != null) _context.QueueBindGroupLayoutDisposal((IntPtr)_chartScatterBindGroupLayout);
            }

            lock (_persistentTextureBindGroups)
            {
                if (!_context.IsDisposed)
                {
                    var cachedBindGroupEnumerator = _persistentTextureBindGroups.Values.GetEnumerator();
                    while (cachedBindGroupEnumerator.MoveNext())
                    {
                        var cachedBg = cachedBindGroupEnumerator.Current;
                        if (cachedBg.BindGroupPtr != 0) _context.QueueBindGroupDisposal((IntPtr)cachedBg.BindGroupPtr);
                    }
                }
                _persistentTextureBindGroups.Clear();
            }

            GpuTexture.OnDisposedWithDevice -= HandleTextureDisposed;
            DxfStaticBuffer.Disposed -= HandleStaticDxfBufferDisposed;

            for (int index = 0;
                 index < _analyticMaskResourcePool.Count;
                 index++)
            {
                DisposeMaskBindGroupResource(
                    _analyticMaskResourcePool[index]);
            }
            _analyticMaskResourcePool.Clear();
            for (int index = 0;
                 index < _analyticMasksToReturnToPool.Count;
                 index++)
            {
                DisposeMaskBindGroupResource(
                    _analyticMasksToReturnToPool[index]);
            }
            _analyticMasksToReturnToPool.Clear();
            for (int index = 0;
                 index < _compiledSceneAnalyticMaskResources.Count;
                 index++)
            {
                DisposeMaskBindGroupResource(
                    _compiledSceneAnalyticMaskResources[index]);
            }
            _compiledSceneAnalyticMaskResources.Clear();

            if (_dummyMaskTexture != null) _dummyMaskTexture.Dispose();
            _dummyMaskSamplingBuffer?.Dispose();
            if (!_context.IsDisposed)
            {
                if (_dummyMaskBindGroup != null) _context.QueueBindGroupDisposal((IntPtr)_dummyMaskBindGroup);
                if (_dummyMaskBindGroupOffscreen != null &&
                    _dummyMaskBindGroupOffscreen != _dummyMaskBindGroup)
                    _context.QueueBindGroupDisposal((IntPtr)_dummyMaskBindGroupOffscreen);
                var maskBindGroupEnumerator = _maskBindGroups.Values.GetEnumerator();
                while (maskBindGroupEnumerator.MoveNext())
                {
                    var resource = maskBindGroupEnumerator.Current;
                    _context.QueueBindGroupDisposal((IntPtr)resource.BindGroupPtr);
                    resource.SamplingBuffer.Dispose();
                }
            }
            _maskBindGroups.Clear();
            var maskRenderResourceEnumerator =
                _maskRenderResources.Values.GetEnumerator();
            while (maskRenderResourceEnumerator.MoveNext())
            {
                DisposeMaskRenderResource(
                    maskRenderResourceEnumerator.Current);
            }
            _maskRenderResources.Clear();
            _maskTextureBounds.Clear();
            ReturnMaskRenderPassDrawCallLists();
            _drawCallListPool.Dispose();
            _clipStack.Dispose();
            _clipScopeIsGeometryMask.Dispose();
            _opacityStack.Dispose();
            _blendModeStack.Dispose();
            _maskStack.Dispose();

            DisposeMaskTexturePool();
            for (int i = 0; i < _advancedBlendPassResources.Count; i++)
            {
                _advancedBlendPassResources[i].UniformBuffer.Dispose();
            }
            _advancedBlendPassResources.Clear();

            _isDisposed = true;
        }
        GC.SuppressFinalize(this);
    }

    private void CreateMsaaResources(uint width, uint height)
    {
        _msaaWidth = width > 0 ? width : 1;
        _msaaHeight = height > 0 ? height : 1;

        var labelPtr = SilkMarshal.StringToPtr("MSAA Color Texture");

        var desc = new TextureDescriptor
        {
            Label = (byte*)labelPtr,
            Usage = TextureUsage.RenderAttachment,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D { Width = _msaaWidth, Height = _msaaHeight, DepthOrArrayLayers = 1 },
            Format = RenderFormat,
            MipLevelCount = 1,
            SampleCount = Options.PrimarySampleCount,
            ViewFormatCount = 0,
            ViewFormats = null
        };

        _msaaTexture = _context.Api.DeviceCreateTexture(_context.Device, &desc);
        SilkMarshal.Free(labelPtr);

        if (_msaaTexture == null)
        {
            throw new InvalidOperationException($"Failed to allocate MSAA Texture {_msaaWidth}x{_msaaHeight}.");
        }

        var viewDesc = new TextureViewDescriptor
        {
            Format = RenderFormat,
            Dimension = TextureViewDimension.Dimension2D,
            BaseMipLevel = 0,
            MipLevelCount = 1,
            BaseArrayLayer = 0,
            ArrayLayerCount = 1,
            Aspect = TextureAspect.All
        };

        _msaaTextureView = _context.Api.TextureCreateView(_msaaTexture, &viewDesc);
        if (_msaaTextureView == null)
        {
            throw new InvalidOperationException($"Failed to create TextureView for MSAA Texture {_msaaWidth}x{_msaaHeight}.");
        }
    }

    private void ReleaseMsaaResources()
    {
        lock (_context.RenderLock)
        {
            if (_context.IsDisposed)
            {
                _msaaTextureView = null;
                _msaaTexture = null;
                return;
            }

            if (_msaaTextureView != null)
            {
                _context.QueueTextureViewDisposal((IntPtr)_msaaTextureView);
                _msaaTextureView = null;
            }

            if (_msaaTexture != null)
            {
                _context.QueueTextureDisposal((IntPtr)_msaaTexture);
                _msaaTexture = null;
            }
        }
    }

    /// <summary>
    /// Releases the textures of the size of the target that only live within a frame: the multisampled color target (four
    /// times the size of the target) and the scratch textures of the advanced blend modes. The next frame creates what it
    /// needs. For a host whose window has not changed for a while; not to be called while a frame is rendered.
    /// </summary>
    /// <returns>True when there was something to release.</returns>
    public bool ReleaseIdleFrameTextures()
    {
        lock (_context.RenderLock)
        {
            if (_isDisposed || _context.IsDisposed ||
                (_msaaTexture == null && _advancedBlendScratchTexture == null && _advancedBlendSourceTexture == null))
            {
                return false;
            }

            ReleaseMsaaResources();
            _advancedBlendScratchTexture?.Dispose();
            _advancedBlendScratchTexture = null;
            _advancedBlendSourceTexture?.Dispose();
            _advancedBlendSourceTexture = null;
            _advancedBlendSourceUnderutilizedFrames = 0;

            // No frame follows that would hand the queued handles to the device and let it free them.
            _context.CleanupPendingResources();
            _context.PollDevice(wait: false);
            return true;
        }
    }

    private static bool RequiresDestinationSampling(GpuBlendMode blendMode)
    {
        return blendMode is
            GpuBlendMode.Multiply or
            GpuBlendMode.Screen or
            GpuBlendMode.Darken or
            GpuBlendMode.Lighten or
            GpuBlendMode.Exclusion or
            GpuBlendMode.Overlay or
            GpuBlendMode.ColorDodge or
            GpuBlendMode.ColorBurn or
            GpuBlendMode.HardLight or
            GpuBlendMode.SoftLight or
            GpuBlendMode.Difference or
            GpuBlendMode.Hue or
            GpuBlendMode.Saturation or
            GpuBlendMode.Color or
            GpuBlendMode.Luminosity;
    }

    private bool HasRasterOperationDrawCall()
    {
        for (int index = 0; index < _drawCalls.Count; index++)
        {
            if (_drawCalls[index].RasterOperation.IsEnabled)
            {
                return true;
            }
        }
        return false;
    }

    private bool CanEncodeAdvancedBlend(in CompositorDrawCall drawCall, GpuTexture targetTexture)
    {
        GpuTexture? patternTexture = drawCall.RasterOperation.TexturePattern?.Texture;
        return (drawCall.Type is DrawCallType.Texture or DrawCallType.HintedGlyphPaint) &&
            IsTextureBindable(drawCall.Texture) &&
            (patternTexture is null || IsTextureBindable(patternTexture)) &&
            (RequiresDestinationSampling(drawCall.BlendMode) ||
                drawCall.RasterOperation.IsEnabled) &&
            (targetTexture.Usage & TextureUsage.TextureBinding) != 0;
    }

    private static bool IsHostBackdropDrawCall(in CompositorDrawCall drawCall)
    {
        return drawCall.Type == DrawCallType.Extension &&
            drawCall.ExtensionId == CompositorBuiltInExtensions.BackdropMaterial &&
            drawCall.DataParam is BackdropMaterialParams
            {
                Source: BackdropMaterialSource.HostBackdrop,
                SourceTexture: null,
                UseFallback: false
            };
    }

    private bool HasHostBackdropDrawCall(GpuTexture targetTexture)
    {
        if ((targetTexture.Usage & TextureUsage.TextureBinding) == 0)
        {
            return false;
        }

        for (int i = 0; i < _drawCalls.Count; i++)
        {
            var drawCall = _drawCalls[i];
            if (IsHostBackdropDrawCall(in drawCall))
            {
                return true;
            }
        }

        return false;
    }

    private bool TryGetAdvancedBlendSourceBounds(
        in CompositorDrawCall drawCall,
        uint targetWidth,
        uint targetHeight,
        out MaskPixelBounds bounds)
    {
        if (drawCall.Type == DrawCallType.HintedGlyphPaint)
            return TryGetHintedGlyphPaintSourceBounds(drawCall, targetWidth, targetHeight, out bounds);
        bounds = default;
        if (drawCall.IndexCount == 0 ||
            drawCall.IndexStart >= (uint)_textureIndicesList.Count ||
            (ulong)drawCall.IndexStart + drawCall.IndexCount > (ulong)_textureIndicesList.Count)
        {
            return false;
        }

        float minX = float.PositiveInfinity;
        float minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float maxY = float.NegativeInfinity;
        var indices = CollectionsMarshal.AsSpan(_textureIndicesList)
            .Slice((int)drawCall.IndexStart, (int)drawCall.IndexCount);
        for (int i = 0; i < indices.Length; i++)
        {
            uint vertexIndex = indices[i];
            if (vertexIndex >= (uint)_textureVerticesList.Count)
            {
                return false;
            }

            Vector2 position = _textureVerticesList[(int)vertexIndex].Position;
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
            {
                return false;
            }

            minX = MathF.Min(minX, position.X);
            minY = MathF.Min(minY, position.Y);
            maxX = MathF.Max(maxX, position.X);
            maxY = MathF.Max(maxY, position.Y);
        }

        return TryGetAdvancedBlendBoundsFromExtents(drawCall, targetWidth, targetHeight,
            minX, minY, maxX, maxY, out bounds);
    }

    private bool TryGetAdvancedBlendBoundsFromExtents(in CompositorDrawCall drawCall,
        uint targetWidth, uint targetHeight, float minX, float minY, float maxX, float maxY,
        out MaskPixelBounds bounds)
    {
        bounds = default;
        float dpiScale = _currentDpiScale;
        if (!float.IsFinite(dpiScale) || dpiScale <= 0f)
        {
            return false;
        }

        float leftValue = Math.Clamp(MathF.Floor(minX * dpiScale), 0f, targetWidth);
        float topValue = Math.Clamp(MathF.Floor(minY * dpiScale), 0f, targetHeight);
        float rightValue = Math.Clamp(MathF.Ceiling(maxX * dpiScale), 0f, targetWidth);
        float bottomValue = Math.Clamp(MathF.Ceiling(maxY * dpiScale), 0f, targetHeight);
        uint left = (uint)leftValue;
        uint top = (uint)topValue;
        uint right = (uint)rightValue;
        uint bottom = (uint)bottomValue;

        if (drawCall.ClipRect.HasValue)
        {
            if (!TryComputeScissorRect(
                    drawCall.ClipRect.Value,
                    dpiScale,
                    0,
                    0,
                    targetWidth,
                    targetHeight,
                    out uint clipX,
                    out uint clipY,
                    out uint clipWidth,
                    out uint clipHeight))
            {
                return false;
            }

            left = Math.Max(left, clipX);
            top = Math.Max(top, clipY);
            right = Math.Min(right, clipX + clipWidth);
            bottom = Math.Min(bottom, clipY + clipHeight);
        }

        if (right <= left || bottom <= top)
        {
            return false;
        }

        bounds = new MaskPixelBounds(left, top, right - left, bottom - top);
        return true;
    }

    private bool TryGetAdvancedBlendSourceCapacity(
        GpuTexture targetTexture,
        out uint sourceWidth,
        out uint sourceHeight)
    {
        sourceWidth = 0;
        sourceHeight = 0;
        for (int i = 0; i < _drawCalls.Count; i++)
        {
            var drawCall = _drawCalls[i];
            if (!CanEncodeAdvancedBlend(in drawCall, targetTexture) ||
                !TryGetAdvancedBlendSourceBounds(
                    in drawCall,
                    targetTexture.Width,
                    targetTexture.Height,
                    out var bounds))
            {
                continue;
            }

            sourceWidth = Math.Max(sourceWidth, bounds.Width);
            sourceHeight = Math.Max(sourceHeight, bounds.Height);
        }

        return sourceWidth > 0 && sourceHeight > 0;
    }

    private void EnsureAdvancedBlendResources(
        uint width,
        uint height,
        uint sourceWidth,
        uint sourceHeight,
        TextureFormat format)
    {
        const TextureUsage usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding;
        if (_advancedBlendScratchTexture == null ||
            _advancedBlendScratchTexture.Width != width ||
            _advancedBlendScratchTexture.Height != height ||
            _advancedBlendScratchTexture.Format != format)
        {
            _advancedBlendScratchTexture?.Dispose();
            _advancedBlendScratchTexture = new GpuTexture(
                _context,
                width,
                height,
                format,
                usage,
                "Advanced blend scratch",
                alphaMode: GpuTextureAlphaMode.Premultiplied);
        }

        bool sourceNeedsGrowth = _advancedBlendSourceTexture == null ||
            _advancedBlendSourceTexture.Width < sourceWidth ||
            _advancedBlendSourceTexture.Height < sourceHeight;
        bool sourceFormatChanged = _advancedBlendSourceTexture != null &&
            _advancedBlendSourceTexture.Format != format;
        bool sourceIsUnderutilized = _advancedBlendSourceTexture != null &&
            (ulong)sourceWidth * sourceHeight * 2UL <=
                (ulong)_advancedBlendSourceTexture.Width * _advancedBlendSourceTexture.Height;
        if (sourceIsUnderutilized)
        {
            _advancedBlendSourceUnderutilizedFrames++;
        }
        else
        {
            _advancedBlendSourceUnderutilizedFrames = 0;
        }

        bool sourceShouldShrink =
            _advancedBlendSourceUnderutilizedFrames >= AdvancedBlendShrinkDelayFrames;
        if (sourceNeedsGrowth || sourceFormatChanged || sourceShouldShrink)
        {
            _advancedBlendSourceTexture?.Dispose();
            _advancedBlendSourceTexture = new GpuTexture(
                _context,
                sourceWidth,
                sourceHeight,
                format,
                usage,
                "Bounded advanced blend source",
                alphaMode: GpuTextureAlphaMode.Premultiplied);
            _advancedBlendSourceUnderutilizedFrames = 0;
        }
    }

    private void ReleaseIdleAdvancedBlendTextures()
    {
        if (_advancedBlendScratchTexture == null &&
            _advancedBlendSourceTexture == null)
        {
            return;
        }

        if (_frameNumber - _advancedBlendLastUsedFrame < AdvancedBlendShrinkDelayFrames)
        {
            return;
        }

        _advancedBlendScratchTexture?.Dispose();
        _advancedBlendScratchTexture = null;
        _advancedBlendSourceTexture?.Dispose();
        _advancedBlendSourceTexture = null;
        _advancedBlendSourceUnderutilizedFrames = 0;
    }

    private void EnsureAdvancedBlendLayout()
    {
        if (_advancedBlendBindGroupLayout != null)
        {
            return;
        }

        var entries = stackalloc BindGroupLayoutEntry[4];
        for (var index = 0; index < 3; index++)
        {
            entries[index] = new BindGroupLayoutEntry
            {
                Binding = (uint)index,
                Visibility = ShaderStage.Fragment,
                Texture = new TextureBindingLayout
                {
                    SampleType = TextureSampleType.Float,
                    ViewDimension = TextureViewDimension.Dimension2D,
                    Multisampled = false
                }
            };
        }
        entries[3] = new BindGroupLayoutEntry
        {
            Binding = 3,
            Visibility = ShaderStage.Fragment,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                HasDynamicOffset = false,
                MinBindingSize = (ulong)Marshal.SizeOf<AdvancedBlendSamplingUniforms>()
            }
        };

        var bindGroupLayoutDescriptor = new BindGroupLayoutDescriptor
        {
            EntryCount = 4,
            Entries = entries
        };
        _advancedBlendBindGroupLayout = _context.Api.DeviceCreateBindGroupLayout(
            _context.Device,
            &bindGroupLayoutDescriptor);
        if (_advancedBlendBindGroupLayout == null)
        {
            throw new InvalidOperationException("Failed to create the advanced blend bind group layout.");
        }

        var layouts = stackalloc BindGroupLayout*[1];
        layouts[0] = _advancedBlendBindGroupLayout;
        var pipelineLayoutDescriptor = new PipelineLayoutDescriptor
        {
            BindGroupLayoutCount = 1,
            BindGroupLayouts = layouts
        };
        _advancedBlendPipelineLayout = _context.Api.DeviceCreatePipelineLayout(
            _context.Device,
            &pipelineLayoutDescriptor);
        if (_advancedBlendPipelineLayout == null)
        {
            throw new InvalidOperationException("Failed to create the advanced blend pipeline layout.");
        }
    }

    private AdvancedBlendPassResource AcquireAdvancedBlendPassResource(
        MaskPixelBounds bounds,
        GpuTexture sourceTarget,
        GpuBlendMode blendMode,
        GpuRasterOperation rasterOperation = default)
    {
        AdvancedBlendPassResource resource;
        if (_advancedBlendPassResourceCount < _advancedBlendPassResources.Count)
        {
            resource = _advancedBlendPassResources[_advancedBlendPassResourceCount];
        }
        else
        {
            var uniformBuffer = new GpuBuffer(
                _context,
                256u + (uint)Marshal.SizeOf<AdvancedBlendSamplingUniforms>(),
                BufferUsage.Uniform | BufferUsage.CopyDst,
                "Advanced blend pass uniforms");
            var uniformEntry = new BindGroupEntry
            {
                Binding = 0,
                Buffer = uniformBuffer.BufferPtr,
                Offset = 0,
                Size = (uint)Marshal.SizeOf<GpuUniforms>()
            };
            var descriptor = new BindGroupDescriptor
            {
                Layout = _textureUniformBindGroupLayoutOffscreen,
                EntryCount = 1,
                Entries = &uniformEntry
            };
            var textureUniformBindGroup = _context.Api.DeviceCreateBindGroup(
                _context.Device,
                &descriptor);
            if (textureUniformBindGroup == null)
            {
                uniformBuffer.Dispose();
                throw new InvalidOperationException(
                    "Failed to create the bounded advanced blend source uniform bind group.");
            }

            resource = new AdvancedBlendPassResource
            {
                UniformBuffer = uniformBuffer,
                TextureUniformBindGroupPtr = (nint)textureUniformBindGroup
            };
            _advancedBlendPassResources.Add(resource);
        }

        _advancedBlendPassResourceCount++;
        resource.RasterPatternTexture = rasterOperation.TexturePattern?.Texture;
        float dpiScale = _currentDpiScale;
        float sourceWidth = sourceTarget.Width;
        float sourceHeight = sourceTarget.Height;
        var projection = new Matrix4x4(
            2f * dpiScale / sourceWidth, 0f, 0f, 0f,
            0f, -2f * dpiScale / sourceHeight, 0f, 0f,
            0f, 0f, 1f, 0f,
            -1f - (2f * bounds.X / sourceWidth),
            1f + (2f * bounds.Y / sourceHeight),
            0f,
            1f);
        var sourceUniforms = new GpuUniforms
        {
            Projection = projection,
            Mvp = projection,
            View = Matrix4x4.Identity,
            // Texture.wgsl uses CanvasSize as a physical fragment-position
            // origin only when Pad0 opts this bounded source pass in.
            CanvasSize = new Vector2(bounds.X, bounds.Y),
            DpiScale = dpiScale,
            Pad0 = rasterOperation.IsEnabled ? 2f : 1f
        };
        resource.UniformBuffer.WriteSingle(sourceUniforms);
        TilePatternBrush? patternBrush = rasterOperation.PatternBrush;
        GpuRasterTexturePattern? texturePattern = rasterOperation.TexturePattern;
        resource.UniformBuffer.WriteSingle(
            new AdvancedBlendSamplingUniforms
            {
                SourceOrigin = new Vector2(bounds.X, bounds.Y),
                SourceExtent = new Vector2(bounds.Width, bounds.Height),
                BlendMode = (uint)blendMode,
                OperationKind = rasterOperation.IsEnabled ? 1u : 0u,
                RasterOperationCode = rasterOperation.Code,
                PatternKind = texturePattern is not null
                    ? 2u
                    : patternBrush is null ? 0u : 1u,
                PatternColor = rasterOperation.PatternColor,
                PatternBackgroundColor = patternBrush?.BackgroundColor ?? default,
                PatternOrigin = texturePattern is not null
                    ? texturePattern.Origin * dpiScale
                    : patternBrush is null
                        ? default
                        : patternBrush.Origin * dpiScale,
                PatternMaskLow = patternBrush is null
                    ? 0u
                    : (uint)patternBrush.Pattern,
                PatternMaskHigh = patternBrush is null
                    ? 0u
                    : (uint)(patternBrush.Pattern >> 32),
                PatternFlags = (patternBrush is not null &&
                    patternBrush.BackgroundColor.W <= 0f
                    ? 1u
                    : 0u) | (IsLinearBlendingEnabled ? 4u : 0u),
                PatternTextureExtent = texturePattern is null
                    ? default
                    : new Vector2(
                        texturePattern.Texture.Width,
                        texturePattern.Texture.Height)
            },
            256);
        return resource;
    }

    private RenderPipeline* GetAdvancedBlendPipeline()
    {
        if (_advancedBlendPipeline != null)
        {
            return _advancedBlendPipeline;
        }

        EnsureAdvancedBlendLayout();
        var shader = _pipelineCache.GetOrCreateShader(
            "AdvancedBlend",
            Shaders.AdvancedBlendShader,
            "Advanced blend shader");
        _advancedBlendPipeline = _pipelineCache.GetOrCreateRenderPipeline(
            $"AdvancedBlendPipeline_{RenderFormat}",
            shader,
            ReadOnlySpan<VertexBufferLayout>.Empty,
            targetFormat: RenderFormat,
            enableBlend: false,
            sampleCount: 1,
            pipelineLayout: _advancedBlendPipelineLayout);
        return _advancedBlendPipeline;
    }

    private RenderPassEncoder* BeginOffscreenTexturePass(
        CommandEncoder* encoder,
        GpuTexture target,
        LoadOp loadOperation,
        Color clearColor)
    {
        var colorAttachment = new RenderPassColorAttachment
        {
            View = target.ViewPtr,
            ResolveTarget = null,
            LoadOp = loadOperation,
            StoreOp = StoreOp.Store,
            ClearValue = clearColor
        };
        var passDescriptor = new RenderPassDescriptor
        {
            ColorAttachmentCount = 1,
            ColorAttachments = &colorAttachment,
            DepthStencilAttachment = null
        };
        var pass = _context.Api.CommandEncoderBeginRenderPass(encoder, &passDescriptor);
        if (pass == null)
        {
            throw new InvalidOperationException("Failed to begin an offscreen texture pass.");
        }

        ApplyRenderPassViewport(pass, target.Width, target.Height, useRenderTargetViewport: false);
        return pass;
    }

    private void EncodeAdvancedBlendSource(
        CommandEncoder* encoder,
        GpuTexture sourceTarget,
        in CompositorDrawCall drawCall,
        MaskPixelBounds bounds,
        AdvancedBlendPassResource passResource)
    {
        var pass = BeginOffscreenTexturePass(
            encoder,
            sourceTarget,
            LoadOp.Clear,
            new Color());
        try
        {
            _context.Api.RenderPassEncoderSetScissorRect(
                pass,
                0,
                0,
                bounds.Width,
                bounds.Height);

            if (drawCall.Type == DrawCallType.HintedGlyphPaint)
            {
                if (passResource.HintedGlyphPaintUniformBindGroupPtr == 0)
                    passResource.HintedGlyphPaintUniformBindGroupPtr =
                        CreateHintedGlyphPaintUniformBindGroup(passResource.UniformBuffer);
                EncodeHintedGlyphPaint(pass, drawCall, isOffscreen: true,
                    (BindGroup*)passResource.HintedGlyphPaintUniformBindGroupPtr,
                    GetDrawCallMaskBindGroup(drawCall, isOffscreen: true),
                    blendOverride: GpuBlendMode.SrcOver);
                return;
            }

            var texture = drawCall.Texture!;
            var pipeline = GetPipeline(
                DrawCallType.Texture,
                GpuBlendMode.SrcOver,
                isOffscreen: true,
                textureAlphaMode: drawCall.TextureAlphaMode);
            var maskBindGroup = GetDrawCallMaskBindGroup(
                drawCall,
                isOffscreen: true);
            _context.Api.RenderPassEncoderSetPipeline(pass, pipeline);
            _context.Api.RenderPassEncoderSetBindGroup(
                pass,
                0,
                (BindGroup*)passResource.TextureUniformBindGroupPtr,
                0,
                null);
            _context.Api.RenderPassEncoderSetVertexBuffer(
                pass,
                0,
                _textureVertexBuffer.BufferPtr,
                0,
                _textureVertexBuffer.Size);
            _context.Api.RenderPassEncoderSetIndexBuffer(
                pass,
                _textureIndexBuffer.BufferPtr,
                IndexFormat.Uint32,
                0,
                _textureIndexBuffer.Size);
            _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);

            var cachedBindGroup = GetOrCreatePersistentTextureBindGroup(
                texture,
                isOffscreen: true,
                drawCall.TextureSamplingMode,
                drawCall.TextureMaxAnisotropy,
                drawCall.TextureAddressModeU,
                drawCall.TextureAddressModeV,
                _textureBindGroupLayoutOffscreen);

            _context.Api.RenderPassEncoderSetBindGroup(
                pass,
                1,
                (BindGroup*)cachedBindGroup.BindGroupPtr,
                0,
                null);
            _context.Api.RenderPassEncoderDrawIndexed(
                pass,
                drawCall.IndexCount,
                1,
                drawCall.IndexStart,
                0,
                0);
        }
        finally
        {
            _context.Api.RenderPassEncoderEnd(pass);
            _context.Api.RenderPassEncoderRelease(pass);
        }
    }

    private void EncodeAdvancedBlendFullscreen(
        CommandEncoder* encoder,
        GpuTexture destination,
        GpuTexture source,
        GpuTexture output,
        AdvancedBlendPassResource passResource)
    {
        EnsureAdvancedBlendLayout();
        var entries = stackalloc BindGroupEntry[4];
        entries[0] = new BindGroupEntry
        {
            Binding = 0,
            TextureView = destination.ViewPtr
        };
        entries[1] = new BindGroupEntry
        {
            Binding = 1,
            TextureView = source.ViewPtr
        };
        entries[2] = new BindGroupEntry
        {
            Binding = 2,
            TextureView = (passResource.RasterPatternTexture ?? source).ViewPtr
        };
        entries[3] = new BindGroupEntry
        {
            Binding = 3,
            Buffer = passResource.UniformBuffer.BufferPtr,
            Offset = 256,
            Size = (uint)Marshal.SizeOf<AdvancedBlendSamplingUniforms>()
        };
        var bindGroupDescriptor = new BindGroupDescriptor
        {
            Layout = _advancedBlendBindGroupLayout,
            EntryCount = 4,
            Entries = entries
        };
        var bindGroup = _context.Api.DeviceCreateBindGroup(
            _context.Device,
            &bindGroupDescriptor);
        if (bindGroup == null)
        {
            throw new InvalidOperationException("Failed to bind advanced blend textures.");
        }

        var pass = BeginOffscreenTexturePass(
            encoder,
            output,
            LoadOp.Clear,
            new Color());
        try
        {
            _context.Api.RenderPassEncoderSetPipeline(
                pass,
                GetAdvancedBlendPipeline());
            _context.Api.RenderPassEncoderSetBindGroup(pass, 0, bindGroup, 0, null);
            _context.Api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
        }
        finally
        {
            _context.Api.RenderPassEncoderEnd(pass);
            _context.Api.RenderPassEncoderRelease(pass);
            _context.Api.BindGroupRelease(bindGroup);
        }
    }

    internal Vector2 ClampToClip(Vector2 p)
    {
        return p;
    }

    private void ClampVectorVerticesToActiveClip(int startIndex)
    {
        if (!_activeClipRect.HasValue)
        {
            return;
        }

        var vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
        for (var index = startIndex; index < vertices.Length; index++)
        {
            var vertex = vertices[index];
            vertex.Position = ClampToClip(vertex.Position);
            vertices[index] = vertex;
        }
    }

    private unsafe bool TryCreateCompiledRenderBundle(
        uint renderWidth,
        uint renderHeight,
        out RenderBundle* bundle)
    {
        bundle = null;
        if (!Options.EnableCompiledRenderBundles ||
            _context.Api is not IWebGpuRenderBundleApi bundleApi ||
            _drawCalls.Count == 0 ||
            renderWidth == 0 ||
            renderHeight == 0 ||
            _maskRenderPasses.Count != 0)
        {
            return false;
        }

        for (int index = 0; index < _drawCalls.Count; index++)
        {
            var drawCall = _drawCalls[index];
            if (drawCall.ClipRect.HasValue ||
                HasMask(drawCall) ||
                drawCall.HasImageEffect ||
                drawCall.Type is not (
                    DrawCallType.Vector or
                    DrawCallType.Text or
                    DrawCallType.Texture) ||
                (drawCall.Type == DrawCallType.Texture &&
                    !IsTextureBindable(drawCall.Texture)))
            {
                return false;
            }
        }

        var colorFormat = RenderFormat;
        var descriptor = new RenderBundleEncoderDescriptor
        {
            ColorFormatCount = 1,
            ColorFormats = &colorFormat,
            DepthStencilFormat = TextureFormat.Undefined,
            SampleCount = Options.PrimarySampleCount
        };
        var encoder = bundleApi.DeviceCreateRenderBundleEncoder(
            _context.Device,
            &descriptor);
        if (encoder == null)
        {
            return false;
        }

        try
        {
            for (int index = 0; index < _drawCalls.Count; index++)
            {
                var drawCall = _drawCalls[index];
                if (drawCall.Type == DrawCallType.Vector)
                {
                    bundleApi.RenderBundleEncoderSetPipeline(
                        encoder,
                        GetVectorPipeline(
                            drawCall,
                            isOffscreen: false,
                            hasMask: false));
                    bundleApi.RenderBundleEncoderSetBindGroup(
                        encoder, 0, _vectorUniformBindGroup, 0, null);
                    bundleApi.RenderBundleEncoderSetBindGroup(
                        encoder, 1, _pathAtlasBindGroup, 0, null);
                    bundleApi.RenderBundleEncoderSetBindGroup(
                        encoder, 2, _dummyMaskBindGroup, 0, null);
                    bundleApi.RenderBundleEncoderSetVertexBuffer(
                        encoder,
                        0,
                        _vectorVertexBuffer.BufferPtr,
                        0,
                        _vectorVertexBuffer.Size);
                    bundleApi.RenderBundleEncoderSetIndexBuffer(
                        encoder,
                        _vectorIndexBuffer.BufferPtr,
                        IndexFormat.Uint32,
                        0,
                        _vectorIndexBuffer.Size);
                    bundleApi.RenderBundleEncoderDrawIndexed(
                        encoder,
                        drawCall.IndexCount,
                        1,
                        drawCall.IndexStart,
                        0,
                        0);
                }
                else if (drawCall.Type == DrawCallType.Text)
                {
                    bundleApi.RenderBundleEncoderSetPipeline(
                        encoder,
                        GetPipeline(
                            DrawCallType.Text,
                            drawCall.BlendMode,
                            isOffscreen: false,
                            hasMask: false));
                    bundleApi.RenderBundleEncoderSetBindGroup(
                        encoder, 0, _textUniformBindGroup, 0, null);
                    bundleApi.RenderBundleEncoderSetBindGroup(
                        encoder, 1, _atlasBindGroup, 0, null);
                    bundleApi.RenderBundleEncoderSetBindGroup(
                        encoder, 2, _dummyMaskBindGroup, 0, null);
                    var textVertexOffset =
                        (ulong)drawCall.IndexStart * GlyphInstanceStride;
                    var textVertexSize =
                        (ulong)drawCall.IndexCount * GlyphInstanceStride;
                    bundleApi.RenderBundleEncoderSetVertexBuffer(
                        encoder,
                        0,
                        _textVertexBuffer.BufferPtr,
                        textVertexOffset,
                        textVertexSize);
                    bundleApi.RenderBundleEncoderDraw(
                        encoder,
                        6,
                        drawCall.IndexCount,
                        0,
                        0);
                }
                else
                {
                    var texture = drawCall.Texture!;
                    bundleApi.RenderBundleEncoderSetPipeline(
                        encoder,
                        GetPipeline(
                            DrawCallType.Texture,
                            drawCall.BlendMode,
                            isOffscreen: false,
                            textureAlphaMode:
                                drawCall.TextureAlphaMode,
                            hasMask: false));
                    bundleApi.RenderBundleEncoderSetBindGroup(
                        encoder, 0, _textureUniformBindGroup, 0, null);
                    var cachedBindGroup =
                        GetOrCreatePersistentTextureBindGroup(
                            texture,
                            isOffscreen: false,
                            drawCall.TextureSamplingMode,
                            drawCall.TextureMaxAnisotropy,
                            drawCall.TextureAddressModeU,
                            drawCall.TextureAddressModeV,
                            _textureBindGroupLayout);
                    bundleApi.RenderBundleEncoderSetBindGroup(
                        encoder,
                        1,
                        (BindGroup*)cachedBindGroup.BindGroupPtr,
                        0,
                        null);
                    bundleApi.RenderBundleEncoderSetBindGroup(
                        encoder, 2, _dummyMaskBindGroup, 0, null);
                    bundleApi.RenderBundleEncoderSetVertexBuffer(
                        encoder,
                        0,
                        _textureVertexBuffer.BufferPtr,
                        0,
                        _textureVertexBuffer.Size);
                    bundleApi.RenderBundleEncoderSetIndexBuffer(
                        encoder,
                        _textureIndexBuffer.BufferPtr,
                        IndexFormat.Uint32,
                        0,
                        _textureIndexBuffer.Size);
                    bundleApi.RenderBundleEncoderDrawIndexed(
                        encoder,
                        drawCall.IndexCount,
                        1,
                        drawCall.IndexStart,
                        0,
                        0);
                }
            }

            var bundleDescriptor = new RenderBundleDescriptor();
            bundle = bundleApi.RenderBundleEncoderFinish(
                encoder,
                &bundleDescriptor);
            return bundle != null;
        }
        finally
        {
            bundleApi.RenderBundleEncoderRelease(encoder);
        }
    }

    private unsafe bool ApplyDrawCallScissor(
        RenderPassEncoder* pass,
        CompositorDrawCall dc,
        bool useRenderTargetViewport,
        Rect? extraClipRect = null)
    {
        uint viewportX = useRenderTargetViewport ? CurrentCanvasPixelXUInt : 0u;
        uint viewportY = useRenderTargetViewport ? CurrentCanvasPixelYUInt : 0u;
        uint targetWidth = CurrentCanvasPixelWidthUInt;
        uint targetHeight = CurrentCanvasPixelHeightUInt;

        Rect? effectiveClip = dc.ClipRect;
        if (useRenderTargetViewport && extraClipRect.HasValue)
        {
            Rect extra = extraClipRect.Value;
            if (effectiveClip.HasValue)
            {
                Rect clip = effectiveClip.Value;
                float x1 = MathF.Max(clip.X, extra.X);
                float y1 = MathF.Max(clip.Y, extra.Y);
                float x2 = MathF.Min(clip.X + clip.Width, extra.X + extra.Width);
                float y2 = MathF.Min(clip.Y + clip.Height, extra.Y + extra.Height);
                if (x2 <= x1 || y2 <= y1)
                {
                    return false;
                }
                effectiveClip = new Rect(x1, y1, x2 - x1, y2 - y1);
            }
            else
            {
                effectiveClip = extra;
            }
        }

        if (useRenderTargetViewport && DamageRect.HasValue)
        {
            Rect damage = DamageRect.Value;
            if (effectiveClip.HasValue)
            {
                Rect clip = effectiveClip.Value;
                float x1 = MathF.Max(clip.X, damage.X);
                float y1 = MathF.Max(clip.Y, damage.Y);
                float x2 = MathF.Min(clip.X + clip.Width, damage.X + damage.Width);
                float y2 = MathF.Min(clip.Y + clip.Height, damage.Y + damage.Height);
                if (x2 <= x1 || y2 <= y1)
                {
                    return false;
                }
                effectiveClip = new Rect(x1, y1, x2 - x1, y2 - y1);
            }
            else
            {
                effectiveClip = damage;
            }
        }

        if (effectiveClip.HasValue)
        {
            if (!TryComputeScissorRect(
                    effectiveClip.Value,
                    _currentDpiScale,
                    viewportX,
                    viewportY,
                    targetWidth,
                    targetHeight,
                    out uint sx,
                    out uint sy,
                    out uint sw,
                    out uint sh))
            {
                return false;
            }

            _context.Api.RenderPassEncoderSetScissorRect(pass, sx, sy, sw, sh);
            return true;
        }

        _context.Api.RenderPassEncoderSetScissorRect(pass, viewportX, viewportY, targetWidth, targetHeight);
        return true;
    }

    private static bool TryComputeScissorRect(
        Rect rect,
        float dpiScale,
        uint viewportX,
        uint viewportY,
        uint targetWidth,
        uint targetHeight,
        out uint sx,
        out uint sy,
        out uint sw,
        out uint sh)
    {
        sx = 0;
        sy = 0;
        sw = 0;
        sh = 0;

        if (dpiScale <= 0f ||
            targetWidth == 0 ||
            targetHeight == 0)
        {
            return false;
        }

        float clipLeft = rect.X * dpiScale;
        float clipTop = rect.Y * dpiScale;
        float clipRight = (rect.X + rect.Width) * dpiScale;
        float clipBottom = (rect.Y + rect.Height) * dpiScale;

        if (!float.IsFinite(clipLeft) ||
            !float.IsFinite(clipTop) ||
            !float.IsFinite(clipRight) ||
            !float.IsFinite(clipBottom) ||
            clipRight <= clipLeft ||
            clipBottom <= clipTop)
        {
            return false;
        }

        float viewportLeft = 0f;
        float viewportTop = 0f;
        float viewportRight = targetWidth;
        float viewportBottom = targetHeight;

        float clippedLeft = Math.Max(viewportLeft, clipLeft);
        float clippedTop = Math.Max(viewportTop, clipTop);
        float clippedRight = Math.Min(viewportRight, clipRight);
        float clippedBottom = Math.Min(viewportBottom, clipBottom);

        if (clippedRight <= clippedLeft ||
            clippedBottom <= clippedTop)
        {
            return false;
        }

        clippedLeft = SnapScissorCoordinate(clippedLeft);
        clippedTop = SnapScissorCoordinate(clippedTop);
        clippedRight = SnapScissorCoordinate(clippedRight);
        clippedBottom = SnapScissorCoordinate(clippedBottom);

        uint localX = (uint)Math.Floor(clippedLeft);
        uint localY = (uint)Math.Floor(clippedTop);
        uint localRight = (uint)Math.Ceiling(clippedRight);
        uint localBottom = (uint)Math.Ceiling(clippedBottom);

        if (localRight <= localX ||
            localBottom <= localY)
        {
            return false;
        }

        sx = viewportX + localX;
        sy = viewportY + localY;
        sw = Math.Min(localRight, targetWidth) - localX;
        sh = Math.Min(localBottom, targetHeight) - localY;
        return sw > 0 && sh > 0;
    }

    private static float SnapScissorCoordinate(float value)
    {
        var rounded = MathF.Round(value);
        return MathF.Abs(value - rounded) <= 0.0001f ? rounded : value;
    }

    private unsafe void ApplyRenderPassViewport(
        RenderPassEncoder* pass,
        uint targetWidth,
        uint targetHeight,
        bool useRenderTargetViewport)
    {
        targetWidth = Math.Max(1u, targetWidth);
        targetHeight = Math.Max(1u, targetHeight);
        var viewport = useRenderTargetViewport
            ? NormalizeRenderTargetViewport(
                _explicitRenderTargetViewport ?? RenderTargetViewport.Full(targetWidth, targetHeight),
                targetWidth,
                targetHeight)
            : RenderTargetViewport.Full(targetWidth, targetHeight);
        _context.Api.RenderPassEncoderSetViewport(
            pass,
            viewport.X,
            viewport.Y,
            viewport.Width,
            viewport.Height,
            0f,
            1f);
    }

    private static RenderTargetViewport NormalizeRenderTargetViewport(
        RenderTargetViewport viewport,
        uint targetWidth,
        uint targetHeight)
    {
        return viewport.Clamp(targetWidth, targetHeight);
    }

    private static uint RoundNonNegativeToUInt(float value)
    {
        if (!float.IsFinite(value) || value <= 0f)
        {
            return 0u;
        }

        return (uint)Math.Round(value);
    }

    ~Compositor()
    {
        // Do not call Dispose() or native WebGPU release APIs during finalization.
    }

    // Helper methods for real-time drop shadows and Gaussian/backdrop blurs
    private void ApplyAndDrawEffect(Visual fe, Matrix4x4 parentTransform)
    {
        if (!TryCaptureSourceCompositeInput(fe, parentTransform))
        {
            PrepareAndDrawEffect(fe, parentTransform, drawOnMain: true);
            return;
        }

        bool savedSuspendHitTestCacheWrites = _suspendHitTestCacheWrites;
        _suspendHitTestCacheWrites = true;
        try
        {
            PrepareAndDrawEffect(fe, parentTransform, drawOnMain: true);
        }
        finally
        {
            _suspendHitTestCacheWrites = savedSuspendHitTestCacheWrites;
        }
    }

    private bool TryCaptureSourceCompositeInput(Visual source, Matrix4x4 parentTransform)
    {
        if (!Options.EnableGpuHitTesting || _suspendHitTestCacheWrites ||
            source is not ISourceGeometryHitTestCommands)
            return false;
        // Capture the original source frame before raster sizing, cache snapping
        // or effect padding. Empty/suppressed raster content can still own input.
        _hitTestCacheBuilder.AddSourceVisual(source, parentTransform,
            null, true, true, _sourceHitTestEmbeddedVisualObserver);
        return true;
    }

    private void PrepareEffectTexture(Visual fe)
    {
        PrepareAndDrawEffect(fe, Matrix4x4.Identity, drawOnMain: false);
    }

    private void PrepareAndDrawEffect(
        Visual fe,
        Matrix4x4 parentTransform,
        bool drawOnMain)
    {
        var effect = fe.Effect;
        if (effect == null) return;
        if (effect is DropShadowEffect analyticShadow &&
            TryHandleAnalyticDropShadowEffect(fe, analyticShadow, parentTransform, drawOnMain))
        {
            return;
        }
        bool captureSourceOpacity = effect is WpfShaderEffect { CaptureSourceVisualOpacity: true };

        float paddingX = 0f;
        float paddingY = 0f;

        if (effect is BlurEffect blur)
        {
            float padding = MathF.Ceiling(
                blur.KernelType == BlurKernelType.Box
                    ? blur.BlurRadius
                    : blur.BlurRadius * 2f);
            paddingX = padding;
            paddingY = padding;
        }
        else if (effect is DropShadowEffect shadow)
        {
            paddingX = MathF.Ceiling(MathF.Max(0f, shadow.BlurRadiusX) * 2f);
            paddingY = MathF.Ceiling(MathF.Max(0f, shadow.BlurRadiusY) * 2f);
        }
        else if (effect is WpfShaderEffect shaderEffect)
        {
            float padding = EffectCaptureFrame.ResolveShaderPadding(shaderEffect.Padding);
            paddingX = padding;
            paddingY = padding;
        }

        if (fe.EffectRasterPadding is { } requestedPadding)
        {
            float padding = EffectCaptureFrame.ResolveRasterPadding(requestedPadding);
            paddingX = padding;
            paddingY = padding;
        }

        Rect contentBounds = fe.EffectContentBounds ??
            new Rect(Vector2.Zero, fe.Size);
        float dpiScale = _currentDpiScale > 0f ? _currentDpiScale : 1f;
        EffectCaptureFrame captureFrame;
        if (effect is WpfShaderEffect { SourceCapture: { } sourceCapture })
        {
            bool valid;
            if (fe.EffectRasterPadding.HasValue)
            {
                // An explicit legacy override keeps its original scalar frame.
                valid = EffectCaptureFrame.TryCreateSource(sourceCapture, fe.EffectSourceTranslation ?? Vector2.Zero,
                    fe.EffectRasterPadding, dpiScale, out captureFrame);
            }
            else
            {
                // Use the exact projection and viewport of this actual target,
                // including nested offscreen targets. Semantic DPI and the final
                // visual affine transform are independent of this capture basis.
                GetRootRenderTargetSize(_currentWidth, _currentHeight, out uint targetWidth, out uint targetHeight);
                var viewport = NormalizeRenderTargetViewport(
                    _explicitRenderTargetViewport ?? RenderTargetViewport.Full(targetWidth, targetHeight),
                    targetWidth, targetHeight);
                valid = EffectCaptureFrame.TryResolveSourcePixelsPerUnit(_currentProjection, viewport, out var pixelsPerUnit);
                captureFrame = default;
                if (valid)
                    valid = EffectCaptureFrame.TryCreateSource(sourceCapture, fe.EffectSourceTranslation ?? Vector2.Zero,
                        pixelsPerUnit, dpiScale, out captureFrame);
            }
            if (!valid)
                throw new InvalidOperationException("Source effect input capture has invalid or unrepresentable source bounds, padding or dimensions.");
        }
        else
        {
            if (contentBounds.IsEmpty) return;
            if (!EffectCaptureFrame.TryCreateResolved(contentBounds, paddingX, paddingY, dpiScale, out captureFrame))
                throw new InvalidOperationException("Effect input capture has nonfinite or unrepresentable bounds or dimensions.");
        }
        Rect paddedRect = captureFrame.PaddedBounds;
        float logicalWidth = captureFrame.LogicalWidth;
        float logicalHeight = captureFrame.LogicalHeight;
        uint logicalRenderWidth = captureFrame.LogicalRenderWidth;
        uint logicalRenderHeight = captureFrame.LogicalRenderHeight;
        uint w = captureFrame.PixelWidth;
        uint h = captureFrame.PixelHeight;

        bool hasCached = _effectTextures.TryGetValue(fe, out var textures);
        int effectCacheKey = effect.GetRenderCacheKey();
        bool hasCachedEffectKey = _effectCacheKeys.TryGetValue(fe, out var cachedEffectKey);
        bool needsUpdate = !hasCached ||
            fe.IsDirty ||
            !hasCachedEffectKey ||
            cachedEffectKey != effectCacheKey ||
            textures!.CaptureFrame is not { } previousFrame ||
            !previousFrame.HasSameCapture(captureFrame) ||
            textures!.SuppressesClearType != _suppressCachedClearType ||
            textures!.Source.Width != w ||
            textures.Source.Height != h;

        if (needsUpdate)
        {
            if (!hasCached)
            {
                var source = new GpuTexture(
                    _context,
                    w,
                    h,
                    RenderFormat,
                    TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                    "Effect Source",
                    alphaMode: GpuTextureAlphaMode.Premultiplied);
                textures = new EffectTextureSet(source);
                _effectTextures[fe] = textures;
            }
            else
            {
                textures!.EnsureSize(w, h);
            }

            var activeTextures = textures!;
            // Only a fully rendered and filtered result may qualify for reuse.
            activeTextures.SuppressesClearType = null;
            activeTextures.CaptureFrame = null;
            bool useFloatBlur = RenderFormat is TextureFormat.Rgba16float or TextureFormat.Rgba32float;
            if (effect is BlurEffect blurResources && blurResources.BlurRadius > 0.01f)
            {
                if (useFloatBlur)
                {
                    activeTextures.EnsureTemporary(
                        _context,
                        w,
                        h,
                        RenderFormat,
                        TextureUsage.RenderAttachment | TextureUsage.TextureBinding);
                    activeTextures.EnsureDestination(
                        _context,
                        w,
                        h,
                        RenderFormat,
                        TextureUsage.RenderAttachment | TextureUsage.TextureBinding);
                }
                else
                {
                    activeTextures.EnsureTemporary(_context, w, h, TextureFormat.Rgba8Unorm);
                    activeTextures.EnsureDestination(_context, w, h);
                }
            }
            else if (effect is DropShadowEffect shadowResources)
            {
                activeTextures.EnsureDestination(_context, w, h);
                if (shadowResources.OpacityMaskVisual is not null)
                {
                    activeTextures.EnsureMaskSource(
                        _context,
                        w,
                        h,
                        RenderFormat);
                }
                else
                {
                    activeTextures.ReleaseMaskSource();
                }
                if (shadowResources.BlurRadiusX > 0.01f ||
                    shadowResources.BlurRadiusY > 0.01f)
                {
                    activeTextures.EnsureTemporary(
                        _context,
                        checked((w + 3u) / 4u),
                        h,
                        TextureFormat.Rgba8Unorm);
                }
                else
                {
                    activeTextures.ReleaseTemporary();
                }
            }
            else
            {
                activeTextures.ReleaseTemporary();
                activeTextures.ReleaseDestination();
                activeTextures.ReleaseMaskSource();
            }

            _elementsRenderingEffects.Add(fe);
            try
            {
                // Keep text/snapping/effect DPI semantics while projecting the
                // exact raster extent, not its integer bookkeeping ceiling.
                RenderOffscreen(
                    fe,
                    logicalRenderWidth,
                    logicalRenderHeight,
                    activeTextures.Source,
                    -(captureFrame.HasPhysicalOrigin ? captureFrame.RasterBounds.Position : paddedRect.Position),
                    dpiScale,
                    includeRootTransform: false,
                    includeRootVisualState: false,
                    logicalExtent: captureFrame.HasPhysicalOrigin ? captureFrame.ProjectionExtent : null,
                    includeRootOpacityOnly: captureSourceOpacity);
            }
            finally
            {
                _elementsRenderingEffects.Remove(fe);
            }

            // 2. Apply compute shader accelerator filter (or FP16 render-pass Gaussian blur for HDR/linear)
            if (fe.Effect is BlurEffect blurEffect)
            {
                if (blurEffect.BlurRadius > 0.01f)
                {
                    if (useFloatBlur)
                    {
                        float sigma = blurEffect.KernelType == BlurKernelType.Box
                            ? blurEffect.BlurRadius * 0.57735027f * dpiScale
                            : blurEffect.BlurRadius * dpiScale;
                        sigma = Math.Clamp(sigma, 0.01f, GpuTextureGaussianBlur.MaximumStandardDeviation);
                        GpuTextureGaussianBlur.Blur(
                            activeTextures.Source,
                            activeTextures.Temporary!,
                            activeTextures.Destination!.ViewPtr,
                            activeTextures.Destination.Format,
                            sigma,
                            GpuTextureColorTransform.Identity);
                        activeTextures.Destination.ColorSpace = WorkingColorSpace;
                        activeTextures.Destination.MarkContentsDirty();
                    }
                    else if (blurEffect.KernelType == BlurKernelType.Box)
                    {
                        _compute.ApplyBoxBlur(
                            activeTextures.Source,
                            activeTextures.Temporary!,
                            activeTextures.Destination!,
                            blurEffect.BlurRadius * dpiScale);
                    }
                    else
                    {
                        _compute.ApplyGaussianBlur(
                            activeTextures.Source,
                            activeTextures.Temporary!,
                            activeTextures.Destination!,
                            blurEffect.BlurRadius * dpiScale);
                    }
                }
            }
            else if (fe.Effect is DropShadowEffect shadowEffect)
            {
                GpuTexture shadowSource = activeTextures.Source;
                if (shadowEffect.OpacityMaskVisual is { } maskVisual)
                {
                    RenderOffscreen(
                        maskVisual,
                        logicalRenderWidth,
                        logicalRenderHeight,
                        activeTextures.MaskSource!,
                        -paddedRect.Position,
                        dpiScale,
                        includeRootTransform: false,
                        includeRootVisualState: false);
                    shadowSource = activeTextures.MaskSource!;
                }
                // We pass zero offset to the compute shader because we handle offset dynamically in DrawTextureOnMain on the CPU
                if (shadowEffect.BlurRadiusX > 0.01f ||
                    shadowEffect.BlurRadiusY > 0.01f)
                {
                    _compute.ApplyDropShadow(
                        shadowSource,
                        activeTextures.Temporary!,
                        activeTextures.Destination!,
                        Vector2.Zero,
                        shadowEffect.Color,
                        shadowEffect.BlurRadiusX * dpiScale,
                        shadowEffect.BlurRadiusY * dpiScale);
                }
                else
                {
                    _compute.ApplySharpDropShadow(
                        shadowSource,
                        activeTextures.Destination!,
                        Vector2.Zero,
                        shadowEffect.Color);
                }
                activeTextures.Destination!.ColorSpace = IsLinearBlendingEnabled
                    ? _colorManagement.InputColorSpace
                    : ProGpuColorSpace.Srgb;
                activeTextures.Destination.MarkContentsDirty();
            }

            _effectCacheKeys[fe] = effectCacheKey;
            activeTextures.CaptureFrame = captureFrame;
            activeTextures.SuppressesClearType = _suppressCachedClearType;
        }

        if (!drawOnMain)
        {
            fe.IsDirty = false;
            return;
        }

        var cachedTextures = textures!;
        var compositeTransform = fe.GetLocalTransform() * parentTransform;
        var compositeScope = PushVisualCompositeScope(fe, compositeTransform, parentTransform,
            includeOpacity: !captureSourceOpacity);
        try
        {
            // Draw the cached texture onto the main swapchain.
            if (fe.Effect is BlurEffect bEff)
            {
                if (bEff.BlurRadius <= 0.01f)
                {
                    // Draw original source directly (no blur!)
                    DrawTextureOnMain(cachedTextures.Source, paddedRect, compositeTransform, fe.HitTestId);
                }
                else
                {
                    // Draw the blurred result back onto the main screen (shifted back by padding)
                    DrawTextureOnMain(cachedTextures.Destination!, paddedRect, compositeTransform, fe.HitTestId);
                }
            }
            else if (fe.Effect is DropShadowEffect sEff)
            {
                // Draw blurred shadow first (at offset, shifted back by padding)
                var shadowRect = new Rect(
                    paddedRect.Position + sEff.Offset,
                    new Vector2(logicalWidth, logicalHeight));
                DrawTextureOnMain(cachedTextures.Destination!, shadowRect, compositeTransform, fe.HitTestId);

                if (sEff.DrawSource)
                {
                    // Draw original source on top (shifted back by padding).
                    DrawTextureOnMain(cachedTextures.Source, paddedRect, compositeTransform, fe.HitTestId);
                }
            }
            else if (fe.Effect is WpfShaderEffect shaderEffect)
            {
                DrawWpfShaderEffectOnMain(fe, shaderEffect, cachedTextures.Source, paddedRect, compositeTransform,
                    captureFrame.TextureUvBounds, captureFrame.HasPhysicalOrigin ? captureFrame.OutputEdges : null);
            }
            else if (fe.Effect is ColorMatrixEffect colorMatrixEffect)
            {
                DrawColorMatrixEffectOnMain(
                    fe,
                    colorMatrixEffect,
                    cachedTextures.Source,
                    paddedRect,
                    compositeTransform);
            }
            else if (fe.Effect is BlendModeEffect blendModeEffect)
            {
                DrawTextureOnMain(
                    cachedTextures.Source,
                    paddedRect,
                    compositeTransform,
                    fe.HitTestId,
                    blendModeEffect.BlendMode);
            }

            AddDescendantVisualHitTestBounds(fe, compositeTransform);
        }
        finally
        {
            PopVisualCompositeScope(fe, compositeScope);
        }

        fe.IsDirty = false;
    }

    private void ApplyAndDrawLayer(Visual node, Matrix4x4 parentTransform,
        Matrix4x4? compositeTransformOverride = null, bool opacityOnly = false)
    {
        if (!TryCaptureSourceCompositeInput(node, parentTransform))
        {
            ApplyAndDrawLayerCore(node, parentTransform, compositeTransformOverride, opacityOnly);
            return;
        }
        bool savedSuspendHitTestCacheWrites = _suspendHitTestCacheWrites;
        _suspendHitTestCacheWrites = true;
        try
        {
            ApplyAndDrawLayerCore(node, parentTransform, compositeTransformOverride, opacityOnly);
        }
        finally
        {
            _suspendHitTestCacheWrites = savedSuspendHitTestCacheWrites;
        }
    }

    private void ApplyAndDrawLayerCore(Visual node, Matrix4x4 parentTransform,
        Matrix4x4? compositeTransformOverride, bool opacityOnly)
    {
        if (!EnsureLayerTexture(node)) return;

        float dpiScale = _currentDpiScale > 0f ? _currentDpiScale : 1f;
        var controlRect = new Rect(Vector2.Zero, node.Size);
        var compositeTransform = compositeTransformOverride ?? node.GetLocalTransform() * parentTransform;
        if (node.LayerCacheSnapsToDevicePixels)
        {
            Vector2 topLeft = Vector2.Transform(
                Vector2.Zero,
                compositeTransform);
            float physicalX = topLeft.X * dpiScale;
            float physicalY = topLeft.Y * dpiScale;
            var snap = new Vector2(
                (physicalX - MathF.Floor(physicalX)) / dpiScale,
                (physicalY - MathF.Floor(physicalY)) / dpiScale);
            compositeTransform *= Matrix4x4.CreateTranslation(
                -snap.X,
                -snap.Y,
                0f);
        }
        var compositeScope = opacityOnly
            ? PushVisualOpacityScope(node, compositeTransform)
            : PushVisualCompositeScope(node, compositeTransform, parentTransform);
        try
        {
            // Draw the cached layer texture onto the main swapchain.
            DrawTextureOnMain(node.LayerTexture!, controlRect, compositeTransform, node.HitTestId);
            AddDescendantVisualHitTestBounds(node, compositeTransform);
        }
        finally
        {
            PopVisualCompositeScope(node, compositeScope);
        }

        node.IsDirty = false;
    }

    private bool EnsureLayerTexture(Visual node)
    {
        // Source refresh may change bounds, scale or commands. It must precede
        // allocation sizing and cached-texture qualification, including empty
        // and zero-scale sources that become visible after invalidation.
        node.PrepareLayerCache();
        if (node.Size.X <= 0f || node.Size.Y <= 0f) return false;

        // Compute high-DPI scaling factor dynamically from the compositor target context
        float dpiScale = _currentDpiScale > 0f ? _currentDpiScale : 1f;
        float layerScale = node.LayerCacheRenderScale;
        if (layerScale <= 0f)
        {
            if (node.LayerTexture != null)
            {
                ReleaseLayerTexture(node, node.LayerTexture);
            }
            node.IsDirty = false;
            return false;
        }
        float rasterScale = dpiScale * layerScale;

        uint logicalRenderWidth = (uint)MathF.Max(1f, MathF.Ceiling(node.Size.X));
        uint logicalRenderHeight = (uint)MathF.Max(1f, MathF.Ceiling(node.Size.Y));
        uint w = (uint)MathF.Max(1f, MathF.Ceiling(node.Size.X * rasterScale));
        uint h = (uint)MathF.Max(1f, MathF.Ceiling(node.Size.Y * rasterScale));

        if (node.LayerTexture != null
            && (node.LayerTexture.IsDisposed || !ReferenceEquals(node.LayerTexture.Context, _context) || node.LayerTexture.Format != RenderFormat))
        {
            ReleaseLayerTexture(node, node.LayerTexture);
        }

        _activeLayerTextureOwners.Add(node);

        bool hasCached = node.LayerTexture != null;
        bool cachedTextureSizeChanged = hasCached
            && (node.LayerTexture!.Width != w || node.LayerTexture.Height != h);
        bool suppressClearType = node.LayerCacheClearTypePolicy is bool enableClearType
            ? !enableClearType : _suppressCachedClearType;
        bool contentChanged = !hasCached
            || node.LayerTextureSubtreeContentVersion != node.SubtreeContentVersion
            || node.LayerTextureHasUntrackedDrawingVisual
            || node is DrawingVisual;
        bool needsUpdate = contentChanged || cachedTextureSizeChanged
            || node.LayerTextureSuppressesClearType != suppressClearType;

        if (needsUpdate)
        {
            if (node.LayerTexture == null)
            {
                node.LayerTexture = new GpuTexture(_context, w, h, RenderFormat, TextureUsage.RenderAttachment | TextureUsage.TextureBinding, "Layer Cache Texture", alphaMode: GpuTextureAlphaMode.Premultiplied);
                _allocatedLayerTextures[node] = node.LayerTexture;
            }
            else if (node.LayerTexture.Width != w || node.LayerTexture.Height != h)
            {
                node.LayerTexture.Resize(w, h);
                _allocatedLayerTextures[node] = node.LayerTexture;
            }

            _elementsRenderingLayers.Add(node);
            bool savedClearTypeSuppression = _suppressCachedClearType;
            bool savedContainsDrawingVisual = _compiledSceneContainsDrawingVisual;
            _suppressCachedClearType = suppressClearType;
            _compiledSceneContainsDrawingVisual = false;
            try
            {
                // Render the subtree of node offscreen centered with 0 padding into node.LayerTexture
                RenderOffscreen(
                    node,
                    logicalRenderWidth,
                    logicalRenderHeight,
                    node.LayerTexture,
                    Vector2.Zero,
                    rasterScale,
                    includeRootTransform: false,
                    includeRootVisualState: false,
                    logicalExtent: node.RequiresLayerCache ? node.Size : null);
                node.LayerTextureSuppressesClearType = suppressClearType;
                node.LayerTextureSubtreeContentVersion = node.SubtreeContentVersion;
                node.LayerTextureHasUntrackedDrawingVisual = _compiledSceneContainsDrawingVisual;
            }
            catch
            {
                // A failed recapture must never qualify the old pixels under
                // a new inherited text policy on the next attempt.
                node.LayerTextureSubtreeContentVersion = -1L;
                node.IsDirty = true;
                throw;
            }
            finally
            {
                _compiledSceneContainsDrawingVisual = savedContainsDrawingVisual || _compiledSceneContainsDrawingVisual;
                _suppressCachedClearType = savedClearTypeSuppression;
                _elementsRenderingLayers.Remove(node);
            }
        }
        return node.LayerTexture != null;
    }

    private void AddDescendantVisualHitTestBounds(Visual visual, Matrix4x4 globalTransform)
    {
        if (!Options.EnableGpuHitTesting ||
            _suspendHitTestCacheWrites ||
            visual is not ContainerVisual container)
        {
            return;
        }

        // Effect and layer subtrees are rendered offscreen with hit-test cache writes
        // suspended. Rebuild their retained visual-owner bounds in the main scene so
        // host input routing keeps the same owner topology as direct composition.
        var children = container.Children;
        for (int index = 0; index < children.Count; index++)
        {
            AddVisualHitTestBoundsSubtree(children[index], globalTransform);
        }
    }

    private void AddVisualHitTestBoundsSubtree(Visual visual, Matrix4x4 parentTransform)
    {
        if (!visual.IsVisible)
            return;
        if (visual is ISourceGeometryHitTestCommands)
        {
            _hitTestCacheBuilder.AddSourceVisual(visual, parentTransform,
                null, true, true, _sourceHitTestEmbeddedVisualObserver);
            return;
        }
        if (visual.Opacity <= 0.0001f) return;

        Matrix4x4 globalTransform = visual.GetLocalTransform() * parentTransform;
        bool hasClip = visual.ClipBounds.HasValue;
        bool hasOuterClip = visual.OuterClipBounds.HasValue;
        bool hasGeometryClip = visual.GeometryClip != null;
        VisualCompositeClip? localCompositeClip =
            visual.LocalCompositeClip;
        ReadOnlySpan<VisualCompositeClip> outerCompositeClips =
            visual.OuterCompositeClips;

        if (hasClip)
        {
            PushHitTestClip(visual.ClipBounds.GetValueOrDefault(), globalTransform);
        }

        if (hasOuterClip)
        {
            PushHitTestClip(visual.OuterClipBounds.GetValueOrDefault(), parentTransform);
        }

        if (localCompositeClip is { } localClip)
        {
            Matrix4x4 transform = localClip.Transform * globalTransform;
            if (localClip.Bounds.HasValue)
            {
                PushHitTestClip(localClip.Bounds.Value, transform);
            }
            else if (localClip.Geometry != null)
            {
                AddHitTestStateCommand(
                    new RenderCommand
                    {
                        Type = RenderCommandType.PushGeometryClip,
                        Path = localClip.Geometry
                    },
                    transform);
            }
        }

        for (int index = 0; index < outerCompositeClips.Length; index++)
        {
            VisualCompositeClip clip = outerCompositeClips[index];
            Matrix4x4 transform = clip.Transform * parentTransform;
            if (clip.Bounds.HasValue)
            {
                PushHitTestClip(clip.Bounds.Value, transform);
            }
            else if (clip.Geometry != null)
            {
                AddHitTestStateCommand(
                    new RenderCommand
                    {
                        Type = RenderCommandType.PushGeometryClip,
                        Path = clip.Geometry
                    },
                    transform);
            }
        }

        if (hasGeometryClip)
        {
            AddHitTestStateCommand(
                new RenderCommand
                {
                    Type = RenderCommandType.PushGeometryClip,
                    Path = visual.GeometryClip
                },
                globalTransform);
        }

        try
        {
            AddVisualHitTestBounds(visual, globalTransform);

            if (visual is ContainerVisual container)
            {
                var children = container.Children;
                for (int index = 0; index < children.Count; index++)
                {
                    AddVisualHitTestBoundsSubtree(children[index], globalTransform);
                }
            }
        }
        finally
        {
            if (hasGeometryClip)
            {
                AddHitTestStateCommand(
                    new RenderCommand
                    {
                        Type = RenderCommandType.PopGeometryClip
                    },
                    Matrix4x4.Identity);
            }

            for (int index = outerCompositeClips.Length - 1;
                 index >= 0;
                 index--)
            {
                if (outerCompositeClips[index].Bounds.HasValue)
                {
                    PopHitTestClip();
                }
                else if (outerCompositeClips[index].Geometry != null)
                {
                    AddHitTestStateCommand(
                        new RenderCommand
                        {
                            Type = RenderCommandType.PopGeometryClip
                        },
                        Matrix4x4.Identity);
                }
            }

            if (localCompositeClip is { } localClipToPop)
            {
                if (localClipToPop.Bounds.HasValue)
                {
                    PopHitTestClip();
                }
                else if (localClipToPop.Geometry != null)
                {
                    AddHitTestStateCommand(
                        new RenderCommand
                        {
                            Type = RenderCommandType.PopGeometryClip
                        },
                        Matrix4x4.Identity);
                }
            }

            if (hasOuterClip)
            {
                PopHitTestClip();
            }

            if (hasClip)
            {
                PopHitTestClip();
            }
        }
    }

    private VisualCompositeScope PushVisualCompositeScope(
        Visual node,
        Matrix4x4 compositeTransform,
        Matrix4x4 parentTransform,
        bool includeOpacity = true)
    {
        var scope = VisualCompositeScope.None;
        if (node.ClipBounds.HasValue)
        {
            bool elideClip = false;
            if (Options.EnableLazyClipElision &&
                ActiveCompilationContext == null &&
                !_useGpuTransformsActive &&
                (!ShouldCollectHitTestDuringRender || _suspendHitTestCacheWrites) &&
                IsAxisAlignedClipTransform(compositeTransform))
            {
                Rect nodeClipRect = node.ClipBounds.Value;
                if (node.TryGetConservativeSubtreeLocalBounds(out _) &&
                    node.SubtreeFitsStrictlyInsideOwnClip)
                {
                    elideClip = true;
                }
                else if (_activeClipRect is { } existingClip)
                {
                    var p0 = Vector2.Transform(new Vector2(nodeClipRect.X, nodeClipRect.Y), compositeTransform);
                    var p1 = Vector2.Transform(new Vector2(nodeClipRect.X + nodeClipRect.Width, nodeClipRect.Y), compositeTransform);
                    var p2 = Vector2.Transform(new Vector2(nodeClipRect.X + nodeClipRect.Width, nodeClipRect.Y + nodeClipRect.Height), compositeTransform);
                    var p3 = Vector2.Transform(new Vector2(nodeClipRect.X, nodeClipRect.Y + nodeClipRect.Height), compositeTransform);
                    float sx1 = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
                    float sy1 = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
                    float sx2 = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
                    float sy2 = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
                    if (sx1 <= existingClip.X &&
                        sy1 <= existingClip.Y &&
                        sx2 >= existingClip.X + existingClip.Width &&
                        sy2 >= existingClip.Y + existingClip.Height)
                    {
                        elideClip = true;
                    }
                }
            }

            if (!elideClip)
            {
                PushClipRect(node.ClipBounds.Value, compositeTransform);
                PushHitTestClip(node.ClipBounds.Value, compositeTransform);
                scope |= VisualCompositeScope.Clip;
            }
        }

        if (node.OuterClipBounds.HasValue)
        {
            PushClipRect(node.OuterClipBounds.Value, parentTransform);
            PushHitTestClip(node.OuterClipBounds.Value, parentTransform);
            scope |= VisualCompositeScope.OuterClip;
        }

        if (node.LocalCompositeClip is { } localClip)
        {
            Matrix4x4 transform =
                localClip.Transform * compositeTransform;
            if (localClip.Bounds.HasValue)
            {
                PushClipRect(localClip.Bounds.Value, transform);
                PushHitTestClip(localClip.Bounds.Value, transform);
                scope |= VisualCompositeScope.LocalCompositeClip;
            }
            else if (localClip.Geometry != null)
            {
                PushGeometryClipValue(localClip.Geometry, transform);
                AddHitTestStateCommand(
                    new RenderCommand
                    {
                        Type = RenderCommandType.PushGeometryClip,
                        Path = localClip.Geometry
                    },
                    transform);
                scope |= VisualCompositeScope.LocalCompositeClip;
            }
        }

        ReadOnlySpan<VisualCompositeClip> outerCompositeClips =
            node.OuterCompositeClips;
        for (int index = 0; index < outerCompositeClips.Length; index++)
        {
            VisualCompositeClip clip = outerCompositeClips[index];
            Matrix4x4 transform = clip.Transform * parentTransform;
            if (clip.Bounds.HasValue)
            {
                PushClipRect(clip.Bounds.Value, transform);
                PushHitTestClip(clip.Bounds.Value, transform);
            }
            else if (clip.Geometry != null)
            {
                PushGeometryClipValue(clip.Geometry, transform);
                AddHitTestStateCommand(
                    new RenderCommand
                    {
                        Type = RenderCommandType.PushGeometryClip,
                        Path = clip.Geometry
                    },
                    transform);
            }
        }
        if (outerCompositeClips.Length != 0)
            scope |= VisualCompositeScope.OuterClipChain;

        if (node.GeometryClip != null)
        {
            PushGeometryClipValue(node.GeometryClip, compositeTransform);
            AddHitTestStateCommand(
                new RenderCommand
                {
                    Type = RenderCommandType.PushGeometryClip,
                    Path = node.GeometryClip
                },
                compositeTransform);
            scope |= VisualCompositeScope.GeometryClip;
        }

        if (includeOpacity)
            scope |= PushVisualOpacityScope(node, compositeTransform);

        return scope;
    }

    private VisualCompositeScope PushVisualOpacityScope(Visual node, Matrix4x4 compositeTransform)
    {
        var scope = VisualCompositeScope.None;
        if (node.Opacity < 1.0f)
        {
            PushOpacityValue(node.Opacity);
            scope |= VisualCompositeScope.Opacity;
        }

        if (node.OpacityMaskBounds.HasValue &&
            (node.OpacityMask != null || node.OpacityMaskPicture != null))
        {
            if (node.OpacityMaskPicture != null)
            {
                PushOpacityMaskValue(
                    node.OpacityMaskPicture,
                    node.OpacityMaskBounds.Value,
                    compositeTransform);
            }
            else
            {
                PushOpacityMaskValue(
                    node.OpacityMask!,
                    node.OpacityMaskBounds.Value,
                    compositeTransform);
            }
            scope |= VisualCompositeScope.OpacityMask;
        }

        return scope;
    }

    private void PopVisualCompositeScope(
        Visual node,
        VisualCompositeScope scope)
    {
        if ((scope & VisualCompositeScope.OpacityMask) != 0)
        {
            PopOpacityMaskValue();
        }

        if ((scope & VisualCompositeScope.Opacity) != 0)
        {
            PopOpacityValue();
        }

        if ((scope & VisualCompositeScope.GeometryClip) != 0)
        {
            AddHitTestStateCommand(
                new RenderCommand
                {
                    Type = RenderCommandType.PopGeometryClip
                },
                Matrix4x4.Identity);
            PopClipRect();
        }

        if ((scope & VisualCompositeScope.OuterClipChain) != 0)
        {
            ReadOnlySpan<VisualCompositeClip> outerCompositeClips =
                node.OuterCompositeClips;
            for (int index = outerCompositeClips.Length - 1;
                 index >= 0;
                 index--)
            {
                if (outerCompositeClips[index].Bounds.HasValue)
                {
                    PopHitTestClip();
                    PopClipRect();
                }
                else if (outerCompositeClips[index].Geometry != null)
                {
                    AddHitTestStateCommand(
                        new RenderCommand
                        {
                            Type = RenderCommandType.PopGeometryClip
                        },
                        Matrix4x4.Identity);
                    PopClipRect();
                }
            }
        }

        if ((scope & VisualCompositeScope.LocalCompositeClip) != 0 &&
            node.LocalCompositeClip is { } localClip)
        {
            if (localClip.Bounds.HasValue)
            {
                PopHitTestClip();
                PopClipRect();
            }
            else if (localClip.Geometry != null)
            {
                AddHitTestStateCommand(
                    new RenderCommand
                    {
                        Type = RenderCommandType.PopGeometryClip
                    },
                    Matrix4x4.Identity);
                PopClipRect();
            }
        }

        if ((scope & VisualCompositeScope.OuterClip) != 0)
        {
            PopHitTestClip();
            PopClipRect();
        }

        if ((scope & VisualCompositeScope.Clip) != 0)
        {
            PopHitTestClip();
            PopClipRect();
        }
    }

    private void DrawTextureOnMain(
        GpuTexture texture,
        Rect localRect,
        Matrix4x4 parentTransform,
        int hitTestId = 0,
        GpuBlendMode? blendMode = null,
        Rect? sourceRect = null,
        Vector4? outputEdges = null)
    {
        var cmd = new RenderCommand
        {
            Type = RenderCommandType.DrawTexture,
            Texture = texture,
            Rect = localRect,
            SrcRect = sourceRect ?? default
        };
        if (outputEdges is { } edges)
        {
            cmd.HasTextureDestinationQuad = true;
            cmd.TextureDestination0 = new Vector2(edges.X, edges.Y);
            cmd.TextureDestination1 = new Vector2(edges.Z, edges.Y);
            cmd.TextureDestination2 = new Vector2(edges.Z, edges.W);
            cmd.TextureDestination3 = new Vector2(edges.X, edges.W);
            cmd.TextureDestinationProjectiveWeights = Vector4.One;
        }
        if (hitTestId != 0)
        {
            AddHitTestCommand(cmd, parentTransform, hitTestId);
        }

        var previousBlendMode = _activeBlendMode;
        if (blendMode.HasValue)
        {
            // Flush preceding geometry with the blend mode under which it was
            // recorded before temporarily overriding the texture composite.
            CommitPendingDrawCalls();
            _activeBlendMode = blendMode.Value;
        }

        try
        {
            CompileTextureCommand(cmd, parentTransform);
        }
        finally
        {
            _activeBlendMode = previousBlendMode;
        }
    }

    private void DrawWpfShaderEffectOnMain(
        Visual visual,
        WpfShaderEffect effect,
        GpuTexture sourceTexture,
        Rect localRect,
        Matrix4x4 parentTransform,
        Vector4 textureUvBounds,
        Vector4? outputEdges)
    {
        var pipeline = GetExtension(CompositorBuiltInExtensions.WpfShaderEffect);
        if (pipeline == null)
        {
            Rect? sourceRect = textureUvBounds == new Vector4(0, 0, 1, 1) ? null :
                new Rect(textureUvBounds.X * sourceTexture.Width, textureUvBounds.Y * sourceTexture.Height,
                    (textureUvBounds.Z - textureUvBounds.X) * sourceTexture.Width,
                    (textureUvBounds.W - textureUvBounds.Y) * sourceTexture.Height);
            DrawTextureOnMain(sourceTexture, localRect, parentTransform, visual.HitTestId,
                sourceRect: sourceRect, outputEdges: outputEdges);
            return;
        }

        if (visual.HitTestId != 0)
        {
            AddHitTestCommand(
                new RenderCommand
                {
                    Type = RenderCommandType.DrawTexture,
                    Rect = localRect
                },
                parentTransform,
                visual.HitTestId);
        }

        CommitPendingDrawCalls();

        if (!_wpfShaderEffectDrawParams.TryGetValue(visual, out var parameters))
        {
            parameters = new WpfShaderEffectParams();
            _wpfShaderEffectDrawParams[visual] = parameters;
        }

        effect.UpdateDrawParameters(parameters, sourceTexture, localRect);
        parameters.TextureUvBounds = textureUvBounds;
        parameters.OutputEdges = outputEdges;

        var cmd = new RenderCommand
        {
            Type = RenderCommandType.DrawExtension,
            ExtensionId = CompositorBuiltInExtensions.WpfShaderEffect,
            DataParam = parameters
        };

        pipeline.Compile(this, null, parentTransform, ref cmd);
        var cmdTransform = cmd.Transform;
        if (cmdTransform == default || cmdTransform == new Matrix4x4())
        {
            cmdTransform = Matrix4x4.Identity;
        }

        _drawCalls.Add(new CompositorDrawCall
        {
            Type = DrawCallType.Extension,
            ExtensionId = cmd.ExtensionId,
            IntParam = cmd.IntParam,
            FloatParam = cmd.FloatParam,
            DataParam = cmd.DataParam,
            PointBufferOffset = (int)_pendingVectorStart,
            PointBufferCount = (int)((uint)_vectorIndicesList.Count - _pendingVectorStart),
            DoubleBufferOffset = cmd.DoubleBufferOffset,
            DoubleBufferCount = cmd.DoubleBufferCount,
            WeightBufferOffset = cmd.WeightBufferOffset,
            WeightBufferCount = cmd.WeightBufferCount,
            FloatBufferOffset = cmd.FloatBufferOffset,
            FloatBufferCount = cmd.FloatBufferCount,
            StaticBuffer = cmd.StaticBuffer,
            Brush = cmd.Brush,
            Pen = cmd.Pen,
            Path = cmd.Path,
            Transform = parentTransform * cmdTransform,
            LineThicknessOrRadius = cmd.RadiusX,
            Scale = cmd.Scale,
            Translate = cmd.Translate,
            Color = ResolveDrawCallBrushColor(cmd.Brush),
            ClipRect = _activeClipRect,
            MaskTexture = _maskStack.Count > 0 ? _maskStack.Peek().Texture : null,
            MaskBindGroupOverride = GetActiveMaskBindGroupOverride(),
            BlendMode = _activeBlendMode
        });

        _pendingVectorStart = (uint)_vectorIndicesList.Count;
        _pendingTextStart = (uint)_textVerticesList.Count;
    }

    private void DrawColorMatrixEffectOnMain(
        Visual visual,
        ColorMatrixEffect effect,
        GpuTexture sourceTexture,
        Rect localRect,
        Matrix4x4 parentTransform)
    {
        if (visual.HitTestId != 0)
        {
            AddHitTestCommand(
                new RenderCommand
                {
                    Type = RenderCommandType.DrawTexture,
                    Rect = localRect
                },
                parentTransform,
                visual.HitTestId);
        }

        var command = new RenderCommand
        {
            Type = RenderCommandType.DrawExtension,
            ExtensionId = CompositorBuiltInExtensions.ImageEffect,
            Texture = sourceTexture,
            TextureSamplingMode = TextureSamplingMode.Linear,
            Rect = localRect,
            HasImageEffect = true,
            ImageEffect = new ImageEffectCommandData(
                brightness: 0f,
                contrast: 1f,
                saturation: 1f,
                grayscale: 0f,
                sepia: 0f,
                invert: 0f,
                blurSigma: 0f,
                maskTexture: null,
                colorMatrix: effect.ColorMatrix,
                luminanceToAlpha: false)
        };
        CompileExtensionCommand(
            provider: null,
            command,
            parentTransform);
    }

    public void RenderOffscreen(
        Visual node,
        CompositorHostFrame hostFrame,
        GpuTexture targetTexture,
        float padding,
        Vector4? clearColor = null,
        bool loadExistingContents = false,
        bool includeRootTransform = true,
        bool includeRootVisualState = true)
    {
        if (!hostFrame.IsValid)
        {
            return;
        }

        RenderOffscreen(
            node,
            hostFrame.LogicalPixelWidth,
            hostFrame.LogicalPixelHeight,
            targetTexture,
            padding,
            hostFrame.DpiScale,
            clearColor,
            loadExistingContents,
            includeRootTransform,
            includeRootVisualState);
    }

    public void RenderOffscreen(
        Visual node,
        uint width,
        uint height,
        GpuTexture targetTexture,
        float padding,
        float dpiScale,
        Vector4? clearColor = null,
        bool loadExistingContents = false,
        bool includeRootTransform = true,
        bool includeRootVisualState = true)
    {
        RenderOffscreen(
            node,
            width,
            height,
            targetTexture,
            new Vector2(padding, padding),
            dpiScale,
            clearColor,
            loadExistingContents,
            includeRootTransform,
            includeRootVisualState);
    }

    private void RenderOffscreen(
        Visual node,
        uint width,
        uint height,
        GpuTexture targetTexture,
        Vector2 rootTranslation,
        float dpiScale,
        Vector4? clearColor = null,
        bool loadExistingContents = false,
        bool includeRootTransform = true,
        bool includeRootVisualState = true,
        Vector2? logicalExtent = null,
        bool includeRootOpacityOnly = false)
    {
        if (IsLinearBlendingEnabled && targetTexture.Format != RenderFormat)
        {
            RenderOffscreenColorManagedResolve(
                node,
                width,
                height,
                targetTexture,
                rootTranslation,
                dpiScale,
                clearColor,
                loadExistingContents,
                includeRootTransform,
                includeRootVisualState,
                logicalExtent,
                includeRootOpacityOnly);
            return;
        }

        _compiledSceneReusable = false;
        lock (_offscreenRenderLock)
        {
            // A cached layer can be materialized while a main-scene command
            // stream is still being compiled. That nested offscreen pass must
            // not end the enclosing frame or release picture texture leases
            // that its already-compiled draw calls still reference.
            var ownsOffscreenFrame =
                _offscreenRenderDepth == 0 &&
                _visualCompilationDepth == 0;
            _offscreenRenderDepth++;
            Exception? offscreenFailure = null;
            try
            {
                if (ownsOffscreenFrame)
                {
                    _context.CleanupPendingResources();
                    _pathAtlas.CleanupFrame(targetTexture.Width, targetTexture.Height);
                    ResetMaskClassificationFrameMetrics();
                }

                var retriedAfterPathAtlasReset = false;
                while (true)
                {
                    try
                    {
                        RenderOffscreenCore(
                            node,
                            width,
                            height,
                            targetTexture,
                            rootTranslation,
                            dpiScale,
                            clearColor,
                            loadExistingContents,
                            includeRootTransform,
                            includeRootVisualState,
                            logicalExtent,
                            includeRootOpacityOnly);
                        break;
                    }
                    catch (PathAtlasCapacityExceededException)
                    {
                        if (retriedAfterPathAtlasReset)
                        {
                            throw CreatePathAtlasTerminalException(_pathAtlas);
                        }

                        retriedAfterPathAtlasReset = true;
                        // A nested layer/effect target is its own offscreen
                        // compilation transaction. Recover it immediately; the
                        // enclosing compilation observes the atlas generation
                        // change, aborts its stale UVs, and performs its own
                        // single bounded retry using the completed cached layer.
                        _pathAtlas.ResetForRenderRetry();
                        ProGpuSceneDiagnostics.WriteLine(
                            "[Compositor] Retrying offscreen compilation after recoverable PathAtlas capacity exhaustion.");
                    }
                }
            }
            catch (Exception failure) { offscreenFailure = failure; throw; }
            finally
            {
                _offscreenRenderDepth--;
                if (ownsOffscreenFrame)
                {
                    try
                    {
                        if (offscreenFailure is null) SweepOwnedShaderTargets();
                    }
                    finally { ReleaseFrameRetainedResourcesPreserving(offscreenFailure); }
                    _frameNumber++;
                    EvictUnusedBindGroups();
                }
            }
        }
    }

    private void RenderOffscreenCore(
        Visual node,
        uint width,
        uint height,
        GpuTexture targetTexture,
        Vector2 rootTranslation,
        float dpiScale,
        Vector4? clearColor,
        bool loadExistingContents,
        bool includeRootTransform,
        bool includeRootVisualState,
        Vector2? logicalExtent,
        bool includeRootOpacityOnly)
    {
        long totalStartTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        using var currentContextScope = WgpuContext.PushCurrent(_context);

        var savedWidth = _currentWidth;
        var savedHeight = _currentHeight;
        var savedDpiScale = _currentDpiScale;
        var savedExplicitRenderTargetWidth = _explicitRenderTargetWidth;
        var savedExplicitRenderTargetHeight = _explicitRenderTargetHeight;
        var savedExplicitRenderTargetViewport = _explicitRenderTargetViewport;
        var savedExplicitDpiScale = _explicitDpiScale;
        _currentWidth = width;
        _currentHeight = height;
        _currentDpiScale = float.IsFinite(dpiScale) && dpiScale > 0f ? dpiScale : 1f;
        _explicitRenderTargetWidth = Math.Max(1u, targetTexture.Width);
        _explicitRenderTargetHeight = Math.Max(1u, targetTexture.Height);
        _explicitRenderTargetViewport = null;
        _explicitDpiScale = _currentDpiScale;
        if (_offscreenRenderDepth == 1)
        {
            ResetIncrementalScenePageFrameMetrics();
        }

        // Cached source geometry keeps exact logical extents even though texture
        // allocation and frame bookkeeping use integer pixel dimensions.
        Vector2 projectionExtent = logicalExtent ?? new Vector2(width, height);
        var projection = new Matrix4x4(
            2.0f / projectionExtent.X, 0f, 0f, 0f,
            0f, -2.0f / projectionExtent.Y, 0f, 0f,
            0f, 0f, 1f, 0f,
            -1.0f, 1.0f, 0f, 1.0f
        );
        var savedProjection = _currentProjection;
        _currentProjection = projection;

        // 2. Save and clear lists
        var savedVectorVertices = RentListSnapshot(_vectorVerticesList, out var savedVectorVerticesCount);
        var savedVectorIndices = RentListSnapshot(_vectorIndicesList, out var savedVectorIndicesCount);
        var savedTextVertices = RentListSnapshot(_textVerticesList, out var savedTextVerticesCount);
        var savedTextureVertices = RentListSnapshot(_textureVerticesList, out var savedTextureVerticesCount);
        var savedTextureIndices = RentListSnapshot(_textureIndicesList, out var savedTextureIndicesCount);
        var savedDrawCalls = RentListSnapshot(_drawCalls, out var savedDrawCallsCount);
        var savedActiveBrushes = RentListSnapshot(_activeBrushes, out var savedActiveBrushesCount);
        var savedActiveTextStyles = RentListSnapshot(_activeTextStyles, out var savedActiveTextStylesCount);
        var savedHintedPaints = _hintedGlyphPaints != null
            ? RentListSnapshot(_hintedGlyphPaints, out _) : null;
        int savedHintedPaintCount = _hintedGlyphPaints?.Count ?? 0;
        var savedLegacyTextVertexCount = _legacyTextVertexCount;
        var savedActiveGradientStops = RentListSnapshot(_activeGradientStops, out var savedActiveGradientStopsCount);
        var savedClipStack = RentStackSnapshot(_clipStack, out var savedClipStackCount);
        var savedClipScopeIsGeometryMask = RentStackSnapshot(_clipScopeIsGeometryMask, out var savedClipScopeIsGeometryMaskCount);
        var savedActiveClipRect = _activeClipRect;
        var savedOpacityStack = RentStackSnapshot(_opacityStack, out var savedOpacityStackCount);
        var savedActiveOpacity = _activeOpacity;
        var savedPendingVectorStart = _pendingVectorStart;
        var savedPendingTextStart = _pendingTextStart;
        var savedCurrentBatchType = _currentBatchType;

        var savedUseGpuTransformsActive = _useGpuTransformsActive;
        var savedCameraViewMatrix = _cameraViewMatrix;
        var savedHasGpuTransformsInFrame = _hasGpuTransformsInFrame;
        var savedGpuTransformsCameraView = _gpuTransformsCameraView;

        var savedBlendModeStack = RentStackSnapshot(_blendModeStack, out var savedBlendModeStackCount);
        var savedActiveBlendMode = _activeBlendMode;
        var savedMaskStack = RentStackSnapshot(_maskStack, out var savedMaskStackCount);
        var savedMaskRenderPasses = RentListSnapshot(_maskRenderPasses, out var savedMaskRenderPassesCount);
        var savedMasksToReturnToPool = RentListSnapshot(_masksToReturnToPool, out var savedMasksToReturnToPoolCount);
        var savedSuspendHitTestCacheWrites = _suspendHitTestCacheWrites;
        var savedHasRenderCullRect = _hasRenderCullRect;
        var savedRenderCullRect = _renderCullRect;

        _useGpuTransformsActive = false;
        _cameraViewMatrix = Matrix4x4.Identity;
        _hasGpuTransformsInFrame = false;
        _gpuTransformsCameraView = Matrix4x4.Identity;
        _suspendHitTestCacheWrites = true;
        _hasRenderCullRect = false;

        _vectorVerticesList.Clear();
        _vectorIndicesList.Clear();
        _textVerticesList.Clear();
        _textureVerticesList.Clear();
        _textureIndicesList.Clear();
        _drawCalls.Clear();
        ClearActiveBrushes();
        _activeTextStyles.Clear();
        _hintedGlyphPaints?.Clear();
        _legacyTextVertexCount = 0;
        _activeGradientStops.Clear();
        _clipStack.Clear();
        _clipScopeIsGeometryMask.Clear();
        _activeClipRect = null;
        _opacityStack.Clear();
        _activeOpacity = 1.0f;
        _currentBatchType = BatchType.None;

        _blendModeStack.Clear();
        _activeBlendMode = GpuBlendMode.SrcOver;
        _maskStack.Clear();
        // The outer frame snapshot still owns these lists. Returning them here
        // clears pending masks and lets the child reuse their storage.
        _maskRenderPasses.Clear();
        _masksToReturnToPool.Clear();

        _pendingVectorStart = 0;
        _pendingTextStart = 0;

        var extensionFrame = BeginExtensionFrame();
        var pathAtlasGenerationAtCompilationStart = _pathAtlas.Generation;
        CommandEncoder* encoder = null;
        int preparedExtensionDrawCallRestoreStart = -1;
        var extensionFrameEnded = false;
        try
        {

        CompileVisualTree(
            node,
            Matrix4x4.Identity,
            rootTranslation,
            includeRootTransform,
            includeRootVisualState,
            includeRootOpacityOnly);

        CommitPendingDrawCalls();
        long compileEndTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

        // Cached layers can be compiled while the outer scene's glyph batch is still
        // active. Submit newly rasterized glyphs before this offscreen render samples
        // the atlas; otherwise the first cached texture captures empty glyph regions
        // and remains visually incomplete until another invalidation rebuilds it.
        // This is a no-op when compilation reused only existing atlas entries.
        _atlas.FlushPendingBatchWork();

        if (_pathAtlas.CapacityExceeded ||
            _pathAtlas.Generation != pathAtlasGenerationAtCompilationStart)
        {
            throw PathAtlasCapacityExceededException.Instance;
        }

        // Upload CPU batches to dynamic GPU buffers
        if (_vectorVerticesList.Count > 0)
        {
            EnsureBufferSize(
                ref _vectorVertexBuffer,
                checked((ulong)_vectorVerticesList.Count * (uint)Marshal.SizeOf<VectorVertex>()),
                BufferUsage.Vertex);
            UploadIncrementalSceneBuffer(
                _vectorVertexBuffer,
                CollectionsMarshal.AsSpan(_vectorVerticesList),
                ref _vectorVertexUploadShadow);
        }
        if (_vectorIndicesList.Count > 0)
        {
            EnsureBufferSize(
                ref _vectorIndexBuffer,
                checked((ulong)_vectorIndicesList.Count * 4UL),
                BufferUsage.Index);
            UploadIncrementalSceneBuffer(
                _vectorIndexBuffer,
                CollectionsMarshal.AsSpan(_vectorIndicesList),
                ref _vectorIndexUploadShadow);
        }

        if (_textVerticesList.Count > 0)
        {
            EnsureBufferSize(
                ref _textVertexBuffer,
                checked((ulong)_textVerticesList.Count * (uint)Marshal.SizeOf<GlyphInstance>()),
                BufferUsage.Vertex);
            UploadIncrementalSceneBuffer(
                _textVertexBuffer,
                CollectionsMarshal.AsSpan(_textVerticesList),
                ref _textVertexUploadShadow);
        }

        if (_textureVerticesList.Count > 0)
        {
            EnsureBufferSize(
                ref _textureVertexBuffer,
                checked((ulong)_textureVerticesList.Count * (uint)Marshal.SizeOf<VectorVertex>()),
                BufferUsage.Vertex);
            UploadIncrementalSceneBuffer(
                _textureVertexBuffer,
                CollectionsMarshal.AsSpan(_textureVerticesList),
                ref _textureVertexUploadShadow);
        }
        if (_textureIndicesList.Count > 0)
        {
            EnsureBufferSize(
                ref _textureIndexBuffer,
                checked((ulong)_textureIndicesList.Count * 4UL),
                BufferUsage.Index);
            UploadIncrementalSceneBuffer(
                _textureIndexBuffer,
                CollectionsMarshal.AsSpan(_textureIndicesList),
                ref _textureIndexUploadShadow);
        }

        var uniformsData = new GpuUniforms
        {
            Projection = projection,
            Mvp = _hasGpuTransformsInFrame ? Matrix4x4.Identity : projection,
            View = _hasGpuTransformsInFrame ? _gpuTransformsCameraView : Matrix4x4.Identity,
            CanvasSize = new Vector2(targetTexture.Width, targetTexture.Height),
            DpiScale = _currentDpiScale
        };
        UploadIncrementalSceneBuffer(
            _uniformBuffer,
            new ReadOnlySpan<GpuUniforms>(&uniformsData, 1),
            ref _uniformUploadShadow);
        EnsureSceneStateBufferCapacity();
        if (_activeBrushes.Count > 0)
        {
            UploadIncrementalSceneBuffer(
                _brushesStorageBuffer,
                CollectionsMarshal.AsSpan(_activeBrushes),
                ref _brushUploadShadow);
        }
        if (_activeTextStyles.Count > 0)
        {
            UploadIncrementalSceneBuffer(
                _textStylesStorageBuffer,
                CollectionsMarshal.AsSpan(_activeTextStyles),
                ref _textStyleUploadShadow);
        }
        if (_activeGradientStops.Count > 0)
        {
            UploadIncrementalSceneBuffer(
                _gradientStopsStorageBuffer,
                CollectionsMarshal.AsSpan(_activeGradientStops),
                ref _gradientStopUploadShadow);
        }
        UploadHintedGlyphPaints();
        _pathAtlas.RasterizePendingPaths();
        RefreshAtlasBindGroupsIfNeeded();
        long uploadEndTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

        preparedExtensionDrawCallRestoreStart =
            PrepareExtensionDrawCalls(isOffscreen: true);

        // Render target view for offscreen GpuTexture
        var targetView = targetTexture.ViewPtr;

        // Render pass for offscreen (1x MSAA)
        encoder = CreateCommandEncoder("Offscreen Compositor Encoder\0"u8);
        EncodePendingSceneUploads(encoder);

        // Run mask render passes first!
        ExecuteMaskRenderPasses(encoder);

        // Clear with transparent color
        var clearVal = new Color { R = 0, G = 0, B = 0, A = 0 };
        if (clearColor.HasValue)
        {
            Vector4 effectiveClear = ConvertColorToWorkingSpace(clearColor.Value);
            clearVal = new Color { R = effectiveClear.X, G = effectiveClear.Y, B = effectiveClear.Z, A = effectiveClear.W };
        }

        var colorAttachment = new RenderPassColorAttachment
        {
            View = targetView,
            ResolveTarget = null,
            LoadOp = loadExistingContents ? LoadOp.Load : LoadOp.Clear,
            StoreOp = StoreOp.Store,
            ClearValue = clearVal
        };

        var passDesc = new RenderPassDescriptor
        {
            ColorAttachmentCount = 1,
            ColorAttachments = &colorAttachment,
            DepthStencilAttachment = null
        };

        var pass = _context.Api.CommandEncoderBeginRenderPass(encoder, &passDesc);
        ApplyRenderPassViewport(pass, targetTexture.Width, targetTexture.Height, useRenderTargetViewport: false);
        var currentRenderTarget = targetTexture;

        DrawCallType? currentType = null;
        GpuBlendMode? currentBlendMode = null;
        BindGroup* currentMaskBindGroup = null;
        bool? currentPipelineHasMask = null;
        byte? currentVectorPipelineKind = null;
        RenderPipeline* currentTexturePipeline = null;
        _advancedBlendPassResourceCount = 0;
        bool hasHostBackdrop = HasHostBackdropDrawCall(targetTexture);
        bool hasAdvancedBlend = TryGetAdvancedBlendSourceCapacity(
                targetTexture,
                out uint advancedBlendSourceWidth,
                out uint advancedBlendSourceHeight);
        if (hasHostBackdrop || hasAdvancedBlend)
        {
            _advancedBlendLastUsedFrame = _frameNumber;
            EnsureAdvancedBlendResources(
                targetTexture.Width,
                targetTexture.Height,
                Math.Max(1u, advancedBlendSourceWidth),
                Math.Max(1u, advancedBlendSourceHeight),
                targetTexture.Format);
        }
        else
        {
            ReleaseIdleAdvancedBlendTextures();
        }

        var drawCallCount = _drawCalls.Count;
        for (var drawCallIndex = 0; drawCallIndex < drawCallCount; drawCallIndex++)
        {
            var dc = _drawCalls[drawCallIndex];
            if (IsHostBackdropDrawCall(in dc) &&
                dc.DataParam is BackdropMaterialParams backdropParameters &&
                _advancedBlendScratchTexture != null)
            {
                _context.Api.RenderPassEncoderEnd(pass);
                _context.Api.RenderPassEncoderRelease(pass);

                var output = ReferenceEquals(currentRenderTarget, targetTexture)
                    ? _advancedBlendScratchTexture
                    : targetTexture;
                var targetBounds = new MaskPixelBounds(
                    0,
                    0,
                    targetTexture.Width,
                    targetTexture.Height);
                var copyPassResource = AcquireAdvancedBlendPassResource(
                    targetBounds,
                    currentRenderTarget,
                    GpuBlendMode.Src);
                EncodeAdvancedBlendFullscreen(
                    encoder,
                    currentRenderTarget,
                    currentRenderTarget,
                    output,
                    copyPassResource);
                currentRenderTarget = output;

                pass = BeginOffscreenTexturePass(
                    encoder,
                    currentRenderTarget,
                    LoadOp.Load,
                    new Color());
                currentType = null;
                currentBlendMode = null;
                currentMaskBindGroup = null;
                currentPipelineHasMask = null;
                currentVectorPipelineKind = null;

                if (ApplyDrawCallScissor(pass, dc, useRenderTargetViewport: false))
                {
                    var pipeline = GetExtension(dc.ExtensionId);
                    if (pipeline != null)
                    {
                        backdropParameters.CapturedHostBackdropTexture =
                            ReferenceEquals(currentRenderTarget, targetTexture)
                                ? _advancedBlendScratchTexture
                                : targetTexture;
                        try
                        {
                            var localDc = dc;
                            pipeline.Render(this, pass, isOffscreen: true, in localDc);
                        }
                        finally
                        {
                            backdropParameters.CapturedHostBackdropTexture = null;
                        }
                    }
                }

                currentType = DrawCallType.Extension;
                continue;
            }

            if (CanEncodeAdvancedBlend(in dc, targetTexture) &&
                TryGetAdvancedBlendSourceBounds(
                    in dc,
                    targetTexture.Width,
                    targetTexture.Height,
                    out var advancedBlendBounds))
            {
                _context.Api.RenderPassEncoderEnd(pass);
                _context.Api.RenderPassEncoderRelease(pass);

                var output = ReferenceEquals(currentRenderTarget, targetTexture)
                    ? _advancedBlendScratchTexture!
                    : targetTexture;
                var advancedBlendPassResource = AcquireAdvancedBlendPassResource(
                    advancedBlendBounds,
                    _advancedBlendSourceTexture!,
                    dc.BlendMode,
                    dc.RasterOperation);
                EncodeAdvancedBlendSource(
                    encoder,
                    _advancedBlendSourceTexture!,
                    in dc,
                    advancedBlendBounds,
                    advancedBlendPassResource);
                EncodeAdvancedBlendFullscreen(
                    encoder,
                    currentRenderTarget,
                    _advancedBlendSourceTexture!,
                    output,
                    advancedBlendPassResource);
                currentRenderTarget = output;

                pass = BeginOffscreenTexturePass(
                    encoder,
                    currentRenderTarget,
                    LoadOp.Load,
                    new Color());
                currentType = null;
                currentBlendMode = null;
                currentMaskBindGroup = null;
                currentVectorPipelineKind = null;
                continue;
            }

            if (!ApplyDrawCallScissor(pass, dc, useRenderTargetViewport: false))
            {
                continue;
            }

            if (dc.Type == DrawCallType.Vector)
            {
                var hasMask = HasMask(dc);
                var vectorPipelineKind = GetVectorPipelineKind(dc);
                var activePipeline = GetVectorPipeline(
                    dc,
                    isOffscreen: true,
                    hasMask: hasMask);
                var maskBindGroup = GetDrawCallMaskBindGroup(dc, isOffscreen: true);

                if (currentType != DrawCallType.Vector ||
                    currentBlendMode != dc.BlendMode ||
                    currentPipelineHasMask != hasMask ||
                    currentVectorPipelineKind != vectorPipelineKind)
                {
                    _context.Api.RenderPassEncoderSetPipeline(pass, activePipeline);
                    fixed (BindGroup** pGrp = &_vectorUniformBindGroupOffscreen)
                    {
                        _context.Api.RenderPassEncoderSetBindGroup(pass, 0, *pGrp, 0, null);
                    }
                    fixed (BindGroup** pPathAtlas = &_pathAtlasBindGroupOffscreen)
                    {
                        _context.Api.RenderPassEncoderSetBindGroup(pass, 1, *pPathAtlas, 0, null);
                    }
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    if (currentType != DrawCallType.Vector)
                    {
                        var buffer = _vectorVertexBuffer.BufferPtr;
                        _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, 0, _vectorVertexBuffer.Size);
                        _context.Api.RenderPassEncoderSetIndexBuffer(pass, _vectorIndexBuffer.BufferPtr, IndexFormat.Uint32, 0, _vectorIndexBuffer.Size);
                    }
                    currentType = DrawCallType.Vector;
                    currentBlendMode = dc.BlendMode;
                    currentMaskBindGroup = maskBindGroup;
                    currentPipelineHasMask = hasMask;
                    currentVectorPipelineKind = vectorPipelineKind;
                    currentTexturePipeline = null;
                }
                else if (currentMaskBindGroup != maskBindGroup)
                {
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    currentMaskBindGroup = maskBindGroup;
                }

                _context.Api.RenderPassEncoderDrawIndexed(pass, dc.IndexCount, 1, dc.IndexStart, 0, 0);
            }
            else if (dc.Type == DrawCallType.Text)
            {
                var hasMask = HasMask(dc);
                var activePipeline = GetPipeline(
                    dc.Type,
                    dc.BlendMode,
                    isOffscreen: true,
                    hasMask: hasMask);
                var maskBindGroup = GetDrawCallMaskBindGroup(dc, isOffscreen: true);

                if (currentType != DrawCallType.Text ||
                    currentBlendMode != dc.BlendMode ||
                    currentPipelineHasMask != hasMask)
                {
                    _context.Api.RenderPassEncoderSetPipeline(pass, activePipeline);
                    fixed (BindGroup** pGrp = &_textUniformBindGroupOffscreen)
                    {
                        _context.Api.RenderPassEncoderSetBindGroup(pass, 0, *pGrp, 0, null);
                    }
                    fixed (BindGroup** pAtlas = &_atlasBindGroupOffscreen)
                    {
                        _context.Api.RenderPassEncoderSetBindGroup(pass, 1, *pAtlas, 0, null);
                    }
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    currentType = DrawCallType.Text;
                    currentBlendMode = dc.BlendMode;
                    currentMaskBindGroup = maskBindGroup;
                    currentPipelineHasMask = hasMask;
                }
                else if (currentMaskBindGroup != maskBindGroup)
                {
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    currentMaskBindGroup = maskBindGroup;
                }

                var buffer = _textVertexBuffer.BufferPtr;
                var textVertexOffset = (ulong)dc.IndexStart * GlyphInstanceStride;
                var textVertexSize = (ulong)dc.IndexCount * GlyphInstanceStride;
                _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, textVertexOffset, textVertexSize);
                _context.Api.RenderPassEncoderDraw(pass, 6, dc.IndexCount, 0, 0);
            }
            else if (dc.Type == DrawCallType.HintedGlyphPaint)
            {
                EncodeHintedGlyphPaint(pass, dc, isOffscreen: true, _hintedGlyphPaintUniformBindGroup,
                    GetDrawCallMaskBindGroup(dc, isOffscreen: true));
                currentType = DrawCallType.HintedGlyphPaint;
                currentMaskBindGroup = null;
                currentPipelineHasMask = null;
            }
            else if (dc.Type == DrawCallType.Texture && IsTextureBindable(dc.Texture))
            {
                var texture = dc.Texture!;
                var hasMask = HasMask(dc);
                var activePipeline = GetPipeline(
                    dc.Type,
                    dc.BlendMode,
                    isOffscreen: true,
                    textureAlphaMode: dc.TextureAlphaMode,
                    hasMask: hasMask);
                var maskBindGroup = GetDrawCallMaskBindGroup(dc, isOffscreen: true);

                if (currentType != DrawCallType.Texture || currentTexturePipeline != activePipeline)
                {
                    _context.Api.RenderPassEncoderSetPipeline(pass, activePipeline);
                    if (currentType != DrawCallType.Texture)
                    {
                        fixed (BindGroup** pGrp = &_textureUniformBindGroupOffscreen)
                        {
                            _context.Api.RenderPassEncoderSetBindGroup(pass, 0, *pGrp, 0, null);
                        }
                        var buffer = _textureVertexBuffer.BufferPtr;
                        _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, 0, _textureVertexBuffer.Size);
                        _context.Api.RenderPassEncoderSetIndexBuffer(pass, _textureIndexBuffer.BufferPtr, IndexFormat.Uint32, 0, _textureIndexBuffer.Size);
                    }
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    currentMaskBindGroup = maskBindGroup;
                    currentType = DrawCallType.Texture;
                    currentBlendMode = dc.BlendMode;
                    currentPipelineHasMask = hasMask;
                    currentTexturePipeline = activePipeline;
                }
                else if (currentMaskBindGroup != maskBindGroup)
                {
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                    currentMaskBindGroup = maskBindGroup;
                }

                var cachedBg = GetOrCreatePersistentTextureBindGroup(
                    texture,
                    isOffscreen: true,
                    dc.TextureSamplingMode,
                    dc.TextureMaxAnisotropy,
                    dc.TextureAddressModeU,
                    dc.TextureAddressModeV,
                    _textureBindGroupLayoutOffscreen);

                var bindGroup = (BindGroup*)cachedBg.BindGroupPtr;
                _context.Api.RenderPassEncoderSetBindGroup(pass, 1, bindGroup, 0, null);
                _context.Api.RenderPassEncoderDrawIndexed(pass, dc.IndexCount, 1, dc.IndexStart, 0, 0);
            }
            else if (dc.Type == DrawCallType.StaticDxf && dc.StaticBuffer != null)
            {
                DrawStaticDxfBuffer(
                    pass,
                    dc.StaticBuffer,
                    dc.Transform,
                    isOffscreen: true,
                    dc.MaskTexture,
                    dc.MaskBindGroupOverride,
                    dc.BlendMode);
                currentType = DrawCallType.StaticDxf;
            }
            else if (dc.Type == DrawCallType.ChartLine)
            {
                RenderChartLine(pass, dc, isOffscreen: true);
                currentType = DrawCallType.ChartLine;
            }
            else if (dc.Type == DrawCallType.ChartScatter)
            {
                RenderChartScatter(pass, dc, isOffscreen: true);
                currentType = DrawCallType.ChartScatter;
            }
            else if (dc.Type == DrawCallType.Extension)
            {
                var pipeline = GetExtension(dc.ExtensionId);
                if (pipeline != null)
                {
                    if (pipeline is ProGPU.Scene.Extensions.SplineExtensionPipeline)
                    {
                        var hasMask = HasMask(dc);
                        var maskBindGroup = GetDrawCallMaskBindGroup(dc, isOffscreen: true);
                        var selectedVectorPipeline = currentType != DrawCallType.Vector ||
                            currentBlendMode != dc.BlendMode ||
                            currentPipelineHasMask != hasMask ||
                            currentVectorPipelineKind != 0;
                        if (selectedVectorPipeline)
                        {
                            var splinePipeline = GetPipeline(
                                DrawCallType.Vector,
                                dc.BlendMode,
                                isOffscreen: true,
                                hasMask: hasMask);
                            _context.Api.RenderPassEncoderSetPipeline(pass, splinePipeline);
                            fixed (BindGroup** pGrp = &_vectorUniformBindGroupOffscreen)
                            {
                                _context.Api.RenderPassEncoderSetBindGroup(pass, 0, *pGrp, 0, null);
                            }
                            fixed (BindGroup** pPathAtlas = &_pathAtlasBindGroupOffscreen)
                            {
                                _context.Api.RenderPassEncoderSetBindGroup(pass, 1, *pPathAtlas, 0, null);
                            }
                            _context.Api.RenderPassEncoderSetVertexBuffer(
                                pass,
                                0,
                                _vectorVertexBuffer.BufferPtr,
                                0,
                                _vectorVertexBuffer.Size);
                            _context.Api.RenderPassEncoderSetIndexBuffer(
                                pass,
                                _vectorIndexBuffer.BufferPtr,
                                IndexFormat.Uint32,
                                0,
                                _vectorIndexBuffer.Size);
                            currentType = DrawCallType.Vector;
                            currentBlendMode = dc.BlendMode;
                            currentPipelineHasMask = hasMask;
                            currentVectorPipelineKind = 0;
                        }

                        if (selectedVectorPipeline || currentMaskBindGroup != maskBindGroup)
                        {
                            _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);
                            currentMaskBindGroup = maskBindGroup;
                        }

                        if (dc.PointBufferCount > 0)
                        {
                            _context.Api.RenderPassEncoderDrawIndexed(pass, (uint)dc.PointBufferCount, 1, (uint)dc.PointBufferOffset, 0, 0);
                        }
                    }
                    else
                    {
                        var localDc = dc;
                        pipeline.Render(this, pass, isOffscreen: true, in localDc);
                        currentType = DrawCallType.Extension;
                    }
                }
            }
        }

        _context.Api.RenderPassEncoderEnd(pass);
        _context.Api.RenderPassEncoderRelease(pass);
        if (!ReferenceEquals(currentRenderTarget, targetTexture))
        {
            var targetBounds = new MaskPixelBounds(
                0,
                0,
                targetTexture.Width,
                targetTexture.Height);
            var copyPassResource = AcquireAdvancedBlendPassResource(
                targetBounds,
                currentRenderTarget,
                GpuBlendMode.Src);
            EncodeAdvancedBlendFullscreen(
                encoder,
                currentRenderTarget,
                currentRenderTarget,
                targetTexture,
                copyPassResource);
        }
        RestorePreparedExtensionDrawCalls(
            preparedExtensionDrawCallRestoreStart);
        preparedExtensionDrawCallRestoreStart = -1;
        EndExtensionFrame(extensionFrame);
        extensionFrameEnded = true;

        var cmdBuffer = FinishCommandEncoder(
            encoder,
            "Offscreen Compositor Command Buffer\0"u8);

        _context.Submit(1, &cmdBuffer);
        RecallSubmittedSceneUpload();

        _context.Api.CommandBufferRelease(cmdBuffer);
        _context.Api.CommandEncoderRelease(encoder);
        targetTexture.AlphaMode = GpuTextureAlphaMode.Premultiplied;
        targetTexture.ColorSpace = IsLinearBlendingEnabled ? WorkingColorSpace : ProGpuColorSpace.Srgb;
        targetTexture.MarkContentsDirty();
        long renderEndTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

        Metrics = new CompositorMetrics
        {
            FrameTimeMs = System.Diagnostics.Stopwatch
                .GetElapsedTime(totalStartTimestamp, renderEndTimestamp).TotalMilliseconds,
            VisualTreeCompileTimeMs = System.Diagnostics.Stopwatch
                .GetElapsedTime(totalStartTimestamp, compileEndTimestamp).TotalMilliseconds,
            GpuUploadTimeMs = System.Diagnostics.Stopwatch
                .GetElapsedTime(compileEndTimestamp, uploadEndTimestamp).TotalMilliseconds,
            RenderPassTimeMs = System.Diagnostics.Stopwatch
                .GetElapsedTime(uploadEndTimestamp, renderEndTimestamp).TotalMilliseconds,
            RenderTargetWidth = targetTexture.Width,
            RenderTargetHeight = targetTexture.Height,
            DpiScale = _currentDpiScale,
            DrawCallsCount = _drawCalls.Count,
            VectorVerticesCount = _vectorVerticesList.Count,
            VectorIndicesCount = _vectorIndicesList.Count,
            TextVerticesCount = _textVerticesList.Count,
            ActiveTextStyleCount = _activeTextStyles.Count,
            LegacyTextVertexCount = _legacyTextVertexCount,
            PathAtlasCachedCount = _pathAtlas.CachedPathCount,
            PathAtlasCpuCacheBytes = _pathAtlas.CompiledPathCacheBytes,
            GlyphAtlasTextureBytes = (ulong)_atlas.AtlasSize * _atlas.AtlasSize,
            ColorGlyphAtlasTextureBytes =
                (ulong)_atlas.ColorAtlasSize * _atlas.ColorAtlasSize * 4UL,
            GlyphUniformStagingBytes = _atlas.UniformStagingBytes,
            GlyphUniformUploadBytes = _atlas.UniformUploadBytes,
            GlyphCoverageStagingBytes = _atlas.CoverageStagingBytes,
            GlyphOutlineGpuBytes = _atlas.AllocatedGpuOutlineBytes,
            PathAtlasTextureBytes = _pathAtlas.PersistentTextureBytes,
            PathAtlasCurrentFramePathCount = _pathAtlas.CurrentFramePathCount,
            PathAtlasCurrentFrameCoverageBytes = _pathAtlas.CurrentFrameCoverageBytes,
            PathAtlasCachedCoverageBytes = _pathAtlas.CachedCoverageBytes,
            PathAtlasCachedPaddedCoverageBytes = _pathAtlas.CachedPaddedCoverageBytes,
            PathAtlasGrowthCount = _pathAtlas.AtlasGrowthCount,
            PathAtlasAvoidedGrowthCount = _pathAtlas.AtlasAvoidedGrowthCount,
            PathAtlasShrinkCount = _pathAtlas.AtlasShrinkCount,
            PathAtlasFramesSinceResize = _pathAtlas.FramesSinceAtlasResize,
            SceneBufferBytes = PersistentSceneBufferBytes,
            BrushStorageBufferBytes = _brushesStorageBuffer.AllocatedSize,
            TextStyleStorageBufferBytes =
                _textStylesStorageBuffer.AllocatedSize,
            GradientStopStorageBufferBytes = _gradientStopsStorageBuffer.AllocatedSize,
            EffectParameterBufferBytes = _compute.PersistentEffectParameterBufferBytes,
            PathRasterStagingBytes = _pathAtlas.LastRasterStagingBytes,
            PathPeakRasterStagingBytes = _pathAtlas.PeakRasterStagingBytes,
            PathPeakRasterWidth = _pathAtlas.PeakRasterWidth,
            PathPeakRasterHeight = _pathAtlas.PeakRasterHeight,
            GlyphAtlasSize = _atlas.AtlasSize,
            GlyphAtlasMaximumSize = _atlas.MaxAtlasSize,
            ColorGlyphAtlasSize = _atlas.ColorAtlasSize,
            ColorGlyphAtlasMaximumSize = _atlas.MaxColorAtlasSize,
            PathAtlasSize = _pathAtlas.AtlasSize,
            PathAtlasWidth = _pathAtlas.AtlasWidth,
            PathAtlasHeight = _pathAtlas.AtlasHeight,
            PathAtlasMaximumSize = _pathAtlas.MaxAtlasSize,
            GlyphOutlineCompiledCount = _atlas.CompiledGpuGlyphCount,
            GlyphOutlineRecordCapacity = _atlas.AllocatedGpuGlyphRecordCapacity,
            GlyphOutlineSegmentCount = _atlas.CompiledGpuSegmentCount,
            GlyphOutlineSegmentCapacity = _atlas.AllocatedGpuSegmentCapacity,
            GlyphOutlineUploadWrites = _atlas.OutlineUploadWriteCount,
            GlyphUniformUploadWrites = _atlas.UniformUploadWriteCount,
            GlyphRasterBatchSubmissions = _atlas.RasterBatchSubmissionCount,
            GlyphRasterBindGroupCreations = _atlas.RasterBindGroupCreationCount,
            GlyphRasterComputePasses = _atlas.RasterComputePassCount,
            GlyphLastBatchNewGlyphCount = _atlas.LastBatchNewGlyphCount,
            ActiveBrushCount = _activeBrushes.Count,
            ActiveGradientStopCount = _activeGradientStops.Count,
            EffectShaderCount = _compute.CachedEffectShaderCount,
            EffectPipelineCount = _compute.CachedEffectPipelineCount,
            SceneShaderCount = _pipelineCache.ShaderCount,
            SceneRenderPipelineCount = _pipelineCache.RenderPipelineCount,
            SceneComputePipelineCount = _pipelineCache.ComputePipelineCount,
            BaseBindGroupLayoutCount = 8,
            BasePipelineLayoutCount = 4,
            BaseBindGroupCount = 6,
            PersistentTextureBindGroupCount = _persistentTextureBindGroups.Count,
            MaskBindGroupCount = _maskBindGroups.Count,
            AnalyticMaskBindGroupCount =
                _analyticMaskResourcePool.Count +
                _analyticMasksToReturnToPool.Count +
                _compiledSceneAnalyticMaskResources.Count,
            MaskRenderBindGroupCount = CountMaskRenderBindGroups(),
            MaskTexturePoolCount = _maskTexturePool.Count,
            MaskTextureRetentionLimit = _maskTextureRetentionLimit,
            MaskTexturePeakDemand = _peakMaskTextureDemand,
            AffineRectangleMaskPeakDemand =
                _peakAffineRectangleMaskDemand,
            RoundedGeometryMaskPeakDemand = _peakRoundedGeometryMaskDemand,
            NonAxisAlignedCanonicalGeometryMaskPeakDemand =
                _peakNonAxisAlignedCanonicalGeometryMaskDemand,
            GeneralGeometryMaskPeakDemand = _peakGeneralGeometryMaskDemand,
            OpacityMaskPeakDemand = _peakOpacityMaskDemand,
            CanonicalGeometryMaskMinimumOffAxis =
                float.IsFinite(_minimumCanonicalGeometryMaskOffAxis)
                    ? _minimumCanonicalGeometryMaskOffAxis
                    : 0f,
            CanonicalGeometryMaskMaximumOffAxis =
                _maximumCanonicalGeometryMaskOffAxis,
            MaskTexturePoolBytes = GetMaskTexturePoolBytes(),
            MaskRenderScratchTextureBytes = GetMaskRenderScratchTextureBytes(),
            MaskRenderPassCount = _lastMaskRenderPassCount,
            MaskRenderDrawCallCount = _lastMaskRenderDrawCallCount,
            MaskCopyBytes = _lastMaskCopyBytes,
            EffectTextureBytes = GetEffectTextureBytes(),
            LayerTextureBytes = GetLayerTextureBytes(),
            AdvancedBlendScratchTextureBytes = GetTextureBytes(_advancedBlendScratchTexture),
            AdvancedBlendSourceTextureBytes = GetTextureBytes(_advancedBlendSourceTexture),
            AdvancedBlendTextureBytes = GetAdvancedBlendTextureBytes(),
            RasterPresentationTextureBytes = GetTextureBytes(_rasterPresentationTexture),
            WavefrontTextureBytes = GetTextureBytes(_wavefrontColorTexture),
            MsaaTextureBytes = GetMsaaTextureBytes(),
            TrackedIntermediateTextureBytes = GetTrackedIntermediateTextureBytes(),
            RetainedCompositionPictureCount =
                _retainedCompositionPictures.Count,
            RetainedCompositionPictureHits =
                _retainedCompositionPictureHits,
            RetainedCompositionPictureMisses =
                _retainedCompositionPictureMisses,
            RetainedCompositionPictureCompilations =
                _retainedCompositionPictureCompilations,
            IncrementalScenePageCount = _incrementalScenePages.Count,
            IncrementalScenePageHits = _incrementalScenePageHits,
            IncrementalScenePageMisses = _incrementalScenePageMisses,
            IncrementalScenePageCompilations =
                _incrementalScenePageCompilations,
            IncrementalScenePageReusedArrays =
                _incrementalScenePageReusedArrays,
            IncrementalScenePageBytes = _incrementalScenePageBytes,
            IncrementalScenePageRejectReason =
                _incrementalScenePageRejectReason,
            IncrementalScenePageMissReason =
                _incrementalScenePageMissReason,
            IncrementalSceneUploadPageWrites =
                _incrementalSceneUploadPageWrites,
            IncrementalSceneUploadBytes =
                _incrementalSceneUploadBytes,
            IncrementalSceneUploadShadowBytes =
                _incrementalSceneUploadShadowBytes,
            IncrementalSceneVectorVertexUploadBytes =
                _incrementalSceneVectorVertexUploadBytes,
            IncrementalSceneVectorIndexUploadBytes =
                _incrementalSceneVectorIndexUploadBytes,
            IncrementalSceneTextVertexUploadBytes =
                _incrementalSceneTextVertexUploadBytes,
            IncrementalSceneTextureVertexUploadBytes =
                _incrementalSceneTextureVertexUploadBytes,
            IncrementalSceneTextureIndexUploadBytes =
                _incrementalSceneTextureIndexUploadBytes,
            IncrementalSceneBrushUploadBytes =
                _incrementalSceneBrushUploadBytes,
            IncrementalSceneTextStyleUploadBytes =
                _incrementalSceneTextStyleUploadBytes,
            IncrementalSceneGradientStopUploadBytes =
                _incrementalSceneGradientStopUploadBytes,
            SceneUploadBatchCount = _sceneUploadBatchCount,
            SceneUploadCopyCount = _sceneUploadCopyCount,
            SceneUploadArenaBytes =
                (_sceneMappedUploadRing?.AllocatedBytes ?? 0UL) +
                (_sceneUploadStagingBuffer?.AllocatedSize ?? 0U),
            SceneCacheHit = false,
            GpuHitTestingEnabled = Options.EnableGpuHitTesting,
            SceneCacheMissReason = "Offscreen render"
        };

        ReturnPendingMaskTexturesToPool();

        EvictUnusedBindGroups();
        }
        catch (PathAtlasCapacityExceededException)
        {
            ReturnPendingMaskTexturesToPool();
            throw;
        }
        finally
        {
            RestorePreparedExtensionDrawCalls(
                preparedExtensionDrawCallRestoreStart);
            preparedExtensionDrawCallRestoreStart = -1;
            if (!extensionFrameEnded)
            {
                EndExtensionFrame(extensionFrame);
            }

            // Restore main lists and state
            RestoreList(_vectorVerticesList, savedVectorVertices, savedVectorVerticesCount);
            RestoreList(_vectorIndicesList, savedVectorIndices, savedVectorIndicesCount);
            RestoreList(_textVerticesList, savedTextVertices, savedTextVerticesCount);
            RestoreList(_textureVerticesList, savedTextureVertices, savedTextureVerticesCount);
            RestoreList(_textureIndicesList, savedTextureIndices, savedTextureIndicesCount);
            RestoreList(_drawCalls, savedDrawCalls, savedDrawCallsCount);
            RestoreList(_activeBrushes, savedActiveBrushes, savedActiveBrushesCount);
            RebuildActiveBrushIndex();
            RestoreList(_activeTextStyles, savedActiveTextStyles, savedActiveTextStylesCount);
            if (savedHintedPaints != null)
                RestoreList(_hintedGlyphPaints!, savedHintedPaints, savedHintedPaintCount);
            else _hintedGlyphPaints?.Clear();
            _legacyTextVertexCount = savedLegacyTextVertexCount;
            RestoreList(_activeGradientStops, savedActiveGradientStops, savedActiveGradientStopsCount);
            RestoreStack(ref _clipStack, savedClipStack, savedClipStackCount);
            RestoreClipScopeStack(savedClipScopeIsGeometryMask, savedClipScopeIsGeometryMaskCount);
            _activeClipRect = savedActiveClipRect;

            RestoreStack(ref _opacityStack, savedOpacityStack, savedOpacityStackCount);
            _activeOpacity = savedActiveOpacity;

            RestoreStack(ref _blendModeStack, savedBlendModeStack, savedBlendModeStackCount);
            _activeBlendMode = savedActiveBlendMode;

            RestoreStack(ref _maskStack, savedMaskStack, savedMaskStackCount);

            ReturnMaskRenderPassDrawCallLists();
            RestoreList(_maskRenderPasses, savedMaskRenderPasses, savedMaskRenderPassesCount);

            RestoreList(_masksToReturnToPool, savedMasksToReturnToPool, savedMasksToReturnToPoolCount);

            _pendingVectorStart = savedPendingVectorStart;
            _pendingTextStart = savedPendingTextStart;
            _currentBatchType = savedCurrentBatchType;

            _useGpuTransformsActive = savedUseGpuTransformsActive;
            _cameraViewMatrix = savedCameraViewMatrix;
            _hasGpuTransformsInFrame = savedHasGpuTransformsInFrame;
            _gpuTransformsCameraView = savedGpuTransformsCameraView;
            _suspendHitTestCacheWrites = savedSuspendHitTestCacheWrites;
            _hasRenderCullRect = savedHasRenderCullRect;
            _renderCullRect = savedRenderCullRect;

            _currentWidth = savedWidth;
            _currentHeight = savedHeight;
            _currentDpiScale = savedDpiScale;
            _explicitRenderTargetWidth = savedExplicitRenderTargetWidth;
            _explicitRenderTargetHeight = savedExplicitRenderTargetHeight;
            _explicitRenderTargetViewport = savedExplicitRenderTargetViewport;
            _explicitDpiScale = savedExplicitDpiScale;
            _currentProjection = savedProjection;

            ReturnStackSnapshot(savedClipStack, savedClipStackCount);
            ReturnStackSnapshot(savedClipScopeIsGeometryMask, savedClipScopeIsGeometryMaskCount);
            ReturnStackSnapshot(savedOpacityStack, savedOpacityStackCount);
            ReturnStackSnapshot(savedBlendModeStack, savedBlendModeStackCount);
            ReturnStackSnapshot(savedMaskStack, savedMaskStackCount);
            ReturnListSnapshot(savedVectorVertices, savedVectorVerticesCount);
            ReturnListSnapshot(savedVectorIndices, savedVectorIndicesCount);
            ReturnListSnapshot(savedTextVertices, savedTextVerticesCount);
            ReturnListSnapshot(savedTextureVertices, savedTextureVerticesCount);
            ReturnListSnapshot(savedTextureIndices, savedTextureIndicesCount);
            ReturnListSnapshot(savedDrawCalls, savedDrawCallsCount);
            ReturnListSnapshot(savedActiveBrushes, savedActiveBrushesCount);
            ReturnListSnapshot(savedActiveTextStyles, savedActiveTextStylesCount);
            if (savedHintedPaints != null) ReturnListSnapshot(savedHintedPaints, savedHintedPaintCount);
            ReturnListSnapshot(savedActiveGradientStops, savedActiveGradientStopsCount);
            ReturnListSnapshot(savedMaskRenderPasses, savedMaskRenderPassesCount);
            ReturnListSnapshot(savedMasksToReturnToPool, savedMasksToReturnToPoolCount);
        }
    }

    public DxfStaticBuffer CompileStaticDxf(
        List<RenderCommand> commands,
        float staticZoom = 1.0f) =>
        CompileStaticDxfCore(commands, staticZoom);

    private static GpuPicture CreateStaticSourcePicture(
        IReadOnlyList<RenderCommand> commands)
    {
        var snapshot = new RenderCommand[commands.Count];
        for (int index = 0; index < snapshot.Length; index++)
        {
            snapshot[index] = commands[index];
        }

        return new GpuPicture(
            snapshot,
            Array.Empty<Vector2>(),
            Array.Empty<double>(),
            Array.Empty<Line3D>(),
            Array.Empty<float>());
    }

    private DxfStaticBuffer CompileStaticDxfCore(
        IReadOnlyList<RenderCommand> commands,
        float staticZoom)
    {
        // Save current lists and states
        var dxfSavedVectorVertices = RentListSnapshot(_vectorVerticesList, out var dxfSavedVectorVerticesCount);
        var dxfSavedVectorIndices = RentListSnapshot(_vectorIndicesList, out var dxfSavedVectorIndicesCount);
        var dxfSavedTextVertices = RentListSnapshot(_textVerticesList, out var dxfSavedTextVerticesCount);
        var dxfSavedTextureVertices = RentListSnapshot(_textureVerticesList, out var dxfSavedTextureVerticesCount);
        var dxfSavedTextureIndices = RentListSnapshot(_textureIndicesList, out var dxfSavedTextureIndicesCount);
        var dxfSavedDrawCalls = RentListSnapshot(_drawCalls, out var dxfSavedDrawCallsCount);
        var dxfSavedActiveBrushes = RentListSnapshot(_activeBrushes, out var dxfSavedActiveBrushesCount);
        var dxfSavedActiveGradientStops = RentListSnapshot(_activeGradientStops, out var dxfSavedActiveGradientStopsCount);
        var dxfSavedCompiledTextRecords = RentListSnapshot(_compiledTextRecords, out var dxfSavedCompiledTextRecordsCount);

        var dxfSavedActiveClipRect = _activeClipRect;
        var dxfSavedClipStack = RentStackSnapshot(_clipStack, out var dxfSavedClipStackCount);
        var dxfSavedClipScopeIsGeometryMask = RentStackSnapshot(_clipScopeIsGeometryMask, out var dxfSavedClipScopeIsGeometryMaskCount);

        var dxfSavedOpacityStack = RentStackSnapshot(_opacityStack, out var dxfSavedOpacityStackCount);
        var dxfSavedActiveOpacity = _activeOpacity;

        var dxfSavedPendingVectorStart = _pendingVectorStart;
        var dxfSavedPendingTextStart = _pendingTextStart;
        var dxfSavedCurrentBatchType = _currentBatchType;

        var dxfSavedUseGpuTransformsActive = _useGpuTransformsActive;
        var dxfSavedCameraViewMatrix = _cameraViewMatrix;
        var dxfSavedHasGpuTransformsInFrame = _hasGpuTransformsInFrame;
        var dxfSavedGpuTransformsCameraView = _gpuTransformsCameraView;

        var dxfSavedBlendModeStack = RentStackSnapshot(_blendModeStack, out var dxfSavedBlendModeStackCount);
        var dxfSavedActiveBlendMode = _activeBlendMode;
        var dxfSavedMaskStack = RentStackSnapshot(_maskStack, out var dxfSavedMaskStackCount);
        var dxfSavedMaskRenderPasses = RentListSnapshot(_maskRenderPasses, out var dxfSavedMaskRenderPassesCount);
        var dxfSavedMasksToReturnToPool = RentListSnapshot(_masksToReturnToPool, out var dxfSavedMasksToReturnToPoolCount);

        // Clear for compilation
        _vectorVerticesList.Clear();
        _vectorIndicesList.Clear();
        _textVerticesList.Clear();
        _textureVerticesList.Clear();
        _textureIndicesList.Clear();
        _drawCalls.Clear();
        ClearActiveBrushes();
        _activeGradientStops.Clear();
        _compiledTextRecords.Clear();

        _activeClipRect = null;
        _clipStack.Clear();
        _clipScopeIsGeometryMask.Clear();

        _opacityStack.Clear();
        _activeOpacity = 1.0f;

        _pendingVectorStart = 0;
        _pendingTextStart = 0;
        _currentBatchType = BatchType.None;

        _useGpuTransformsActive = false;
        _cameraViewMatrix = Matrix4x4.Identity;
        _hasGpuTransformsInFrame = false;
        _gpuTransformsCameraView = Matrix4x4.Identity;

        _blendModeStack.Clear();
        _activeBlendMode = GpuBlendMode.SrcOver;
        _maskStack.Clear();
        _maskRenderPasses.Clear();
        _masksToReturnToPool.Clear();

        var retainedGlyphBuilder = new RetainedGlyphGeometryBuilder();
        ActiveCompilationContext = new StaticCompilationContext
        {
            StaticZoom = staticZoom,
            RetainedGlyphBuilder = retainedGlyphBuilder
        };
        lock (_registeredExtensions)
        {
            var extensionCount = _registeredExtensions.Count;
            for (var extensionIndex = 0; extensionIndex < extensionCount; extensionIndex++)
            {
                var ext = _registeredExtensions[extensionIndex];
                ext.BeginStaticCompile(this, ActiveCompilationContext);
            }
        }

        List<CompositorDrawCall>? staticDrawCalls = null;
        try
        {
            _atlas.BeginBatch();
            var staticDrawCallList = RentDrawCallList(commands.Count);
            staticDrawCalls = staticDrawCallList;
            uint pendingVectorStart = 0;
            uint pendingTextStart = 0;

            void CommitStaticDrawCalls()
            {
                uint vecCount = (uint)_vectorIndicesList.Count - pendingVectorStart;
                if (vecCount > 0)
                {
                    staticDrawCallList.Add(new CompositorDrawCall
                    {
                        Type = DrawCallType.Vector,
                        IndexStart = pendingVectorStart,
                        IndexCount = vecCount,
                    });
                    pendingVectorStart = (uint)_vectorIndicesList.Count;
                }

                uint textCount = (uint)_textVerticesList.Count - pendingTextStart;
                if (textCount > 0)
                {
                    staticDrawCallList.Add(new CompositorDrawCall
                    {
                        Type = DrawCallType.Text,
                        IndexStart = pendingTextStart,
                        IndexCount = textCount,
                    });
                    pendingTextStart = (uint)_textVerticesList.Count;
                }
            }

            var commandCount = commands.Count;
            for (var commandIndex = 0; commandIndex < commandCount; commandIndex++)
            {
                var cmd = commands[commandIndex];
                var activeTransform = cmd.Type != RenderCommandType.DrawPath &&
                    cmd.Transform != default
                        ? cmd.Transform
                        : Matrix4x4.Identity;
                bool savedUseGpuTransformsActive = _useGpuTransformsActive;
                if (cmd.UseGpuTransforms)
                {
                    _useGpuTransformsActive = true;
                }

                switch (cmd.Type)
                {
                    case RenderCommandType.DrawRect:
                        CompileRectCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawPath:
                        CompilePathCommand(cmd, Matrix4x4.Identity);
                        break;
                    case RenderCommandType.DrawHatch:
                        CommitStaticDrawCalls();
                        {
                            var pipeline = GetExtension(CompositorBuiltInExtensions.Hatch);
                            if (pipeline != null)
                            {
                                var localCmd = cmd;
                                pipeline.Compile(this, null, activeTransform, ref localCmd);
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = CompositorBuiltInExtensions.Hatch,
                                    Brush = cmd.Brush,
                                    Path = cmd.Path,
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart)
                                });
                            }
                        }
                        pendingVectorStart = (uint)_vectorIndicesList.Count;
                        pendingTextStart = (uint)_textVerticesList.Count;
                        break;
                    case RenderCommandType.DrawAcisSolid:
                        CommitStaticDrawCalls();
                        {
                            var pipeline = GetExtension(CompositorBuiltInExtensions.AcisSolid);
                            if (pipeline != null)
                            {
                                var localCmd = cmd;
                                pipeline.Compile(this, null, localCmd.Transform, ref localCmd);
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = CompositorBuiltInExtensions.AcisSolid,
                                    Pen = cmd.Pen,
                                    Transform = cmd.Transform,
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart)
                                });
                            }
                        }
                        pendingVectorStart = (uint)_vectorIndicesList.Count;
                        pendingTextStart = (uint)_textVerticesList.Count;
                        break;
                    case RenderCommandType.DrawText:
                        CompileTextCommand(cmd, null, activeTransform);
                        break;
                    case RenderCommandType.DrawGlyphRun:
                        CompileGlyphRunCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawHintedGlyphs:
                        CompileHintedGlyphCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawTexture:
                        CompileTextureCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.PushClip:
                        PushClipRect(cmd.Rect, activeTransform);
                        break;
                    case RenderCommandType.PopClip:
                        PopClipRect();
                        break;
                    case RenderCommandType.DrawLine:
                        CompileLineCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawLine3D:
                        CommitStaticDrawCalls();
                        {
                            var pipeline = GetExtension(CompositorBuiltInExtensions.Line3D);
                            if (pipeline != null)
                            {
                                var localCmd = cmd;
                                pipeline.Compile(this, null, activeTransform, ref localCmd);
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = CompositorBuiltInExtensions.Line3D,
                                    Pen = cmd.Pen,
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart)
                                });
                            }
                        }
                        pendingVectorStart = (uint)_vectorIndicesList.Count;
                        pendingTextStart = (uint)_textVerticesList.Count;
                        break;
                    case RenderCommandType.DrawEllipse:
                        CompileEllipseCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawDotGrid:
                        CompileDotGridCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawDeviceDotGrid:
                        CompileDeviceDotGridCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawCircle:
                        CompileCircleCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawRoundedRect:
                        CompileRoundedRectCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawBezier:
                        CompileBezierCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawCubicBezier:
                        CompileCubicBezierCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawPolyline:
                        CompilePolylineCommand(null, cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawSpline:
                        CommitStaticDrawCalls();
                        {
                            var pipeline = GetExtension(CompositorBuiltInExtensions.Spline);
                            if (pipeline != null)
                            {
                                var localCmd = cmd;
                                pipeline.Compile(this, null, activeTransform, ref localCmd);
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = CompositorBuiltInExtensions.Spline,
                                    Pen = cmd.Pen,
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart)
                                });
                            }
                        }
                        pendingVectorStart = (uint)_vectorIndicesList.Count;
                        pendingTextStart = (uint)_textVerticesList.Count;
                        break;
                    case RenderCommandType.DrawExtension:
                        {
                            var pipeline = GetExtension(cmd.ExtensionId);
                            if (pipeline != null)
                            {
                                CommitStaticDrawCalls();
                                var localCmd = cmd;
                                var compileTransform = ResolveStaticExtensionCompileTransform(
                                    localCmd.ExtensionId,
                                    activeTransform,
                                    localCmd.Transform);
                                pipeline.Compile(this, null, compileTransform, ref localCmd);
                                var cmdTransform = localCmd.Transform;
                                if (cmdTransform == default || cmdTransform == new Matrix4x4())
                                {
                                    cmdTransform = Matrix4x4.Identity;
                                }
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = localCmd.ExtensionId,
                                    IntParam = localCmd.IntParam,
                                    FloatParam = localCmd.FloatParam,
                                    DataParam = localCmd.DataParam,
                                    Texture = localCmd.Texture,
                                    TextureSamplingMode = localCmd.TextureSamplingMode,
                                    HasImageEffect = localCmd.HasImageEffect,
                                    ImageEffect = localCmd.ResolveImageEffect(null),
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart),
                                    DoubleBufferOffset = localCmd.DoubleBufferOffset,
                                    DoubleBufferCount = localCmd.DoubleBufferCount,
                                    WeightBufferOffset = localCmd.WeightBufferOffset,
                                    WeightBufferCount = localCmd.WeightBufferCount,
                                    FloatBufferOffset = localCmd.FloatBufferOffset,
                                    FloatBufferCount = localCmd.FloatBufferCount,
                                    StaticBuffer = localCmd.StaticBuffer,
                                    Brush = localCmd.Brush,
                                    Pen = localCmd.Pen,
                                    Path = localCmd.Path,
                                    Transform = Matrix4x4.Identity * cmdTransform,
                                    LineThicknessOrRadius = localCmd.RadiusX,
                                    Scale = localCmd.Scale,
                                    Translate = localCmd.Translate,
                                    Color = ResolveDrawCallBrushColor(localCmd.Brush),
                                    ClipRect = _activeClipRect,
                                    MaskTexture = _maskStack.Count > 0 ? _maskStack.Peek().Texture : null,
                                    MaskBindGroupOverride = GetActiveMaskBindGroupOverride(),
                                    BlendMode = _activeBlendMode
                                });
                                pendingVectorStart = (uint)_vectorIndicesList.Count;
                                pendingTextStart = (uint)_textVerticesList.Count;
                            }
                        }
                        break;
                    case RenderCommandType.FillTriangle:
                        CompileFillTriangleCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawVertexMesh:
                        CompileVertexMeshCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawPointBatch:
                        CompilePointBatchCommand(null, cmd, activeTransform);
                        break;
                    case RenderCommandType.FillQuad:
                        CompileFillQuadCommand(cmd, activeTransform);
                        break;
                }

                _useGpuTransformsActive = savedUseGpuTransformsActive;
            }
            for (int i = 0; i < _vectorVerticesList.Count; i++)
            {
                var v = _vectorVerticesList[i];
                v.ShapeType += 200f;
                _vectorVerticesList[i] = v;
            }
            for (int i = 0; i < _textVerticesList.Count; i++)
            {
                var v = _textVerticesList[i];
                v.ScaleBoldItalicUseMvp.W = ForceTextUseMvp(v.ScaleBoldItalicUseMvp.W);
                _textVerticesList[i] = v;
            }

            CommitStaticDrawCalls();

            GpuPicture nativeSourcePicture =
                CreateStaticSourcePicture(commands);
            DxfStaticBuffer staticBuffer;
            try
            {
                staticBuffer = new DxfStaticBuffer(
                    _context,
                    _vectorVerticesList.ToArray(),
                    _vectorIndicesList.ToArray(),
                    _textVerticesList.ToArray(),
                    retainedGlyphBuilder.GetRecords(),
                    retainedGlyphBuilder.GetSegments(),
                    retainedGlyphBuilder.GetInstances(),
                    _activeBrushes.ToArray(),
                    _activeGradientStops.ToArray(),
                    staticDrawCallList.ToArray(),
                    nativeSourcePicture,
                    staticZoom);
            }
            catch
            {
                nativeSourcePicture.Dispose();
                throw;
            }

            staticBuffer.TextRecords = _compiledTextRecords.ToArray();

            lock (_registeredExtensions)
            {
                var extensionCount = _registeredExtensions.Count;
                for (var extensionIndex = 0; extensionIndex < extensionCount; extensionIndex++)
                {
                    var ext = _registeredExtensions[extensionIndex];
                    ext.EndStaticCompile(this, ActiveCompilationContext, staticBuffer);
                }
            }

            staticBuffer.InitializeBindGroups(
                _vectorUniformBindGroupLayout,
                _vectorUniformBindGroupLayoutOffscreen,
                _textUniformBindGroupLayout,
                _textUniformBindGroupLayoutOffscreen,
                _retainedGlyphBindGroupLayout
            );

            return staticBuffer;
        }
        finally
        {
            _atlas.EndBatch();
            ActiveCompilationContext = null;

            // Restore dynamic lists and states
            RestoreList(_vectorVerticesList, dxfSavedVectorVertices, dxfSavedVectorVerticesCount);
            RestoreList(_vectorIndicesList, dxfSavedVectorIndices, dxfSavedVectorIndicesCount);
            RestoreList(_textVerticesList, dxfSavedTextVertices, dxfSavedTextVerticesCount);
            RestoreList(_textureVerticesList, dxfSavedTextureVertices, dxfSavedTextureVerticesCount);
            RestoreList(_textureIndicesList, dxfSavedTextureIndices, dxfSavedTextureIndicesCount);
            RestoreList(_drawCalls, dxfSavedDrawCalls, dxfSavedDrawCallsCount);
            RestoreList(_activeBrushes, dxfSavedActiveBrushes, dxfSavedActiveBrushesCount);
            RebuildActiveBrushIndex();
            RestoreList(_activeGradientStops, dxfSavedActiveGradientStops, dxfSavedActiveGradientStopsCount);
            RestoreList(_compiledTextRecords, dxfSavedCompiledTextRecords, dxfSavedCompiledTextRecordsCount);

            _activeClipRect = dxfSavedActiveClipRect;
            RestoreStack(ref _clipStack, dxfSavedClipStack, dxfSavedClipStackCount);
            RestoreClipScopeStack(dxfSavedClipScopeIsGeometryMask, dxfSavedClipScopeIsGeometryMaskCount);

            RestoreStack(ref _opacityStack, dxfSavedOpacityStack, dxfSavedOpacityStackCount);
            _activeOpacity = dxfSavedActiveOpacity;

            _pendingVectorStart = dxfSavedPendingVectorStart;
            _pendingTextStart = dxfSavedPendingTextStart;
            _currentBatchType = dxfSavedCurrentBatchType;

            _useGpuTransformsActive = dxfSavedUseGpuTransformsActive;
            _cameraViewMatrix = dxfSavedCameraViewMatrix;
            _hasGpuTransformsInFrame = dxfSavedHasGpuTransformsInFrame;
            _gpuTransformsCameraView = dxfSavedGpuTransformsCameraView;

            RestoreStack(ref _blendModeStack, dxfSavedBlendModeStack, dxfSavedBlendModeStackCount);
            _activeBlendMode = dxfSavedActiveBlendMode;

            RestoreStack(ref _maskStack, dxfSavedMaskStack, dxfSavedMaskStackCount);

            ReturnMaskRenderPassDrawCallLists();
            RestoreList(_maskRenderPasses, dxfSavedMaskRenderPasses, dxfSavedMaskRenderPassesCount);

            RestoreList(_masksToReturnToPool, dxfSavedMasksToReturnToPool, dxfSavedMasksToReturnToPoolCount);

            ReturnStackSnapshot(dxfSavedClipStack, dxfSavedClipStackCount);
            ReturnStackSnapshot(dxfSavedClipScopeIsGeometryMask, dxfSavedClipScopeIsGeometryMaskCount);
            ReturnStackSnapshot(dxfSavedOpacityStack, dxfSavedOpacityStackCount);
            ReturnStackSnapshot(dxfSavedBlendModeStack, dxfSavedBlendModeStackCount);
            ReturnStackSnapshot(dxfSavedMaskStack, dxfSavedMaskStackCount);
            ReturnListSnapshot(dxfSavedVectorVertices, dxfSavedVectorVerticesCount);
            ReturnListSnapshot(dxfSavedVectorIndices, dxfSavedVectorIndicesCount);
            ReturnListSnapshot(dxfSavedTextVertices, dxfSavedTextVerticesCount);
            ReturnListSnapshot(dxfSavedTextureVertices, dxfSavedTextureVerticesCount);
            ReturnListSnapshot(dxfSavedTextureIndices, dxfSavedTextureIndicesCount);
            ReturnListSnapshot(dxfSavedDrawCalls, dxfSavedDrawCallsCount);
            ReturnListSnapshot(dxfSavedActiveBrushes, dxfSavedActiveBrushesCount);
            ReturnListSnapshot(dxfSavedActiveGradientStops, dxfSavedActiveGradientStopsCount);
            ReturnListSnapshot(dxfSavedCompiledTextRecords, dxfSavedCompiledTextRecordsCount);
            ReturnListSnapshot(dxfSavedMaskRenderPasses, dxfSavedMaskRenderPassesCount);
            ReturnListSnapshot(dxfSavedMasksToReturnToPool, dxfSavedMasksToReturnToPoolCount);
            if (staticDrawCalls != null)
            {
                ReturnDrawCallList(staticDrawCalls);
            }
        }
    }

    public DxfStaticBuffer CompileStaticDxf(DrawingContext context, float staticZoom = 1.0f)
    {
        // Save current lists and states
        var dxfSavedVectorVertices = RentListSnapshot(_vectorVerticesList, out var dxfSavedVectorVerticesCount);
        var dxfSavedVectorIndices = RentListSnapshot(_vectorIndicesList, out var dxfSavedVectorIndicesCount);
        var dxfSavedTextVertices = RentListSnapshot(_textVerticesList, out var dxfSavedTextVerticesCount);
        var dxfSavedTextureVertices = RentListSnapshot(_textureVerticesList, out var dxfSavedTextureVerticesCount);
        var dxfSavedTextureIndices = RentListSnapshot(_textureIndicesList, out var dxfSavedTextureIndicesCount);
        var dxfSavedDrawCalls = RentListSnapshot(_drawCalls, out var dxfSavedDrawCallsCount);
        var dxfSavedActiveBrushes = RentListSnapshot(_activeBrushes, out var dxfSavedActiveBrushesCount);
        var dxfSavedActiveGradientStops = RentListSnapshot(_activeGradientStops, out var dxfSavedActiveGradientStopsCount);
        var dxfSavedCompiledTextRecords = RentListSnapshot(_compiledTextRecords, out var dxfSavedCompiledTextRecordsCount);

        var dxfSavedActiveClipRect = _activeClipRect;
        var dxfSavedClipStack = RentStackSnapshot(_clipStack, out var dxfSavedClipStackCount);
        var dxfSavedClipScopeIsGeometryMask = RentStackSnapshot(_clipScopeIsGeometryMask, out var dxfSavedClipScopeIsGeometryMaskCount);

        var dxfSavedOpacityStack = RentStackSnapshot(_opacityStack, out var dxfSavedOpacityStackCount);
        var dxfSavedActiveOpacity = _activeOpacity;

        var dxfSavedPendingVectorStart = _pendingVectorStart;
        var dxfSavedPendingTextStart = _pendingTextStart;
        var dxfSavedCurrentBatchType = _currentBatchType;

        var dxfSavedUseGpuTransformsActive = _useGpuTransformsActive;
        var dxfSavedCameraViewMatrix = _cameraViewMatrix;
        var dxfSavedHasGpuTransformsInFrame = _hasGpuTransformsInFrame;
        var dxfSavedGpuTransformsCameraView = _gpuTransformsCameraView;

        var dxfSavedBlendModeStack = RentStackSnapshot(_blendModeStack, out var dxfSavedBlendModeStackCount);
        var dxfSavedActiveBlendMode = _activeBlendMode;
        var dxfSavedMaskStack = RentStackSnapshot(_maskStack, out var dxfSavedMaskStackCount);
        var dxfSavedMaskRenderPasses = RentListSnapshot(_maskRenderPasses, out var dxfSavedMaskRenderPassesCount);
        var dxfSavedMasksToReturnToPool = RentListSnapshot(_masksToReturnToPool, out var dxfSavedMasksToReturnToPoolCount);

        // Clear for compilation
        _vectorVerticesList.Clear();
        _vectorIndicesList.Clear();
        _textVerticesList.Clear();
        _textureVerticesList.Clear();
        _textureIndicesList.Clear();
        _drawCalls.Clear();
        ClearActiveBrushes();
        _activeGradientStops.Clear();
        _compiledTextRecords.Clear();

        _activeClipRect = null;
        _clipStack.Clear();
        _clipScopeIsGeometryMask.Clear();

        _opacityStack.Clear();
        _activeOpacity = 1.0f;

        _pendingVectorStart = 0;
        _pendingTextStart = 0;
        _currentBatchType = BatchType.None;

        _useGpuTransformsActive = false;
        _cameraViewMatrix = Matrix4x4.Identity;
        _hasGpuTransformsInFrame = false;
        _gpuTransformsCameraView = Matrix4x4.Identity;

        _blendModeStack.Clear();
        _activeBlendMode = GpuBlendMode.SrcOver;
        _maskStack.Clear();
        _maskRenderPasses.Clear();
        _masksToReturnToPool.Clear();

        var retainedGlyphBuilder = new RetainedGlyphGeometryBuilder();
        ActiveCompilationContext = new StaticCompilationContext
        {
            StaticZoom = staticZoom,
            RetainedGlyphBuilder = retainedGlyphBuilder
        };
        lock (_registeredExtensions)
        {
            var extensionCount = _registeredExtensions.Count;
            for (var extensionIndex = 0; extensionIndex < extensionCount; extensionIndex++)
            {
                var ext = _registeredExtensions[extensionIndex];
                ext.BeginStaticCompile(this, ActiveCompilationContext);
            }
        }

        List<CompositorDrawCall>? staticDrawCalls = null;
        try
        {
            _atlas.BeginBatch();
            var staticDrawCallList = RentDrawCallList(context.Commands.Count);
            staticDrawCalls = staticDrawCallList;
            uint pendingVectorStart = 0;
            uint pendingTextStart = 0;

            void CommitStaticDrawCalls()
            {
                uint vecCount = (uint)_vectorIndicesList.Count - pendingVectorStart;
                if (vecCount > 0)
                {
                    staticDrawCallList.Add(new CompositorDrawCall
                    {
                        Type = DrawCallType.Vector,
                        IndexStart = pendingVectorStart,
                        IndexCount = vecCount,
                    });
                    pendingVectorStart = (uint)_vectorIndicesList.Count;
                }

                uint textCount = (uint)_textVerticesList.Count - pendingTextStart;
                if (textCount > 0)
                {
                    staticDrawCallList.Add(new CompositorDrawCall
                    {
                        Type = DrawCallType.Text,
                        IndexStart = pendingTextStart,
                        IndexCount = textCount,
                    });
                    pendingTextStart = (uint)_textVerticesList.Count;
                }
            }

            var commands = context.Commands;
            var commandCount = commands.Count;
            for (var commandIndex = 0; commandIndex < commandCount; commandIndex++)
            {
                var cmd = commands[commandIndex];
                var activeTransform = cmd.Type != RenderCommandType.DrawPath &&
                    cmd.Transform != default
                        ? cmd.Transform
                        : Matrix4x4.Identity;
                bool savedUseGpuTransformsActive = _useGpuTransformsActive;
                if (cmd.UseGpuTransforms)
                {
                    _useGpuTransformsActive = true;
                }

                switch (cmd.Type)
                {
                    case RenderCommandType.DrawRect:
                        CompileRectCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawPath:
                        CompilePathCommand(cmd, Matrix4x4.Identity);
                        break;
                    case RenderCommandType.DrawHatch:
                        CommitStaticDrawCalls();
                        {
                            var pipeline = GetExtension(CompositorBuiltInExtensions.Hatch);
                            if (pipeline != null)
                            {
                                var localCmd = cmd;
                                pipeline.Compile(this, context, activeTransform, ref localCmd);
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = CompositorBuiltInExtensions.Hatch,
                                    Brush = cmd.Brush,
                                    Path = cmd.Path,
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart)
                                });
                            }
                        }
                        pendingVectorStart = (uint)_vectorIndicesList.Count;
                        pendingTextStart = (uint)_textVerticesList.Count;
                        break;
                    case RenderCommandType.DrawAcisSolid:
                        CommitStaticDrawCalls();
                        {
                            var pipeline = GetExtension(CompositorBuiltInExtensions.AcisSolid);
                            if (pipeline != null)
                            {
                                var localCmd = cmd;
                                pipeline.Compile(this, context, localCmd.Transform, ref localCmd);
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = CompositorBuiltInExtensions.AcisSolid,
                                    Pen = cmd.Pen,
                                    Transform = cmd.Transform,
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart)
                                });
                            }
                        }
                        pendingVectorStart = (uint)_vectorIndicesList.Count;
                        pendingTextStart = (uint)_textVerticesList.Count;
                        break;
                    case RenderCommandType.DrawText:
                        CompileTextCommand(cmd, null, activeTransform);
                        break;
                    case RenderCommandType.DrawGlyphRun:
                        CompileGlyphRunCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawHintedGlyphs:
                        CompileHintedGlyphCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawTexture:
                        CompileTextureCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.PushClip:
                        PushClipRect(cmd.Rect, activeTransform);
                        break;
                    case RenderCommandType.PopClip:
                        PopClipRect();
                        break;
                    case RenderCommandType.DrawLine:
                        CompileLineCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawLine3D:
                        CommitStaticDrawCalls();
                        {
                            var pipeline = GetExtension(CompositorBuiltInExtensions.Line3D);
                            if (pipeline != null)
                            {
                                var localCmd = cmd;
                                pipeline.Compile(this, context, activeTransform, ref localCmd);
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = CompositorBuiltInExtensions.Line3D,
                                    Pen = cmd.Pen,
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart)
                                });
                            }
                        }
                        pendingVectorStart = (uint)_vectorIndicesList.Count;
                        pendingTextStart = (uint)_textVerticesList.Count;
                        break;
                    case RenderCommandType.DrawEllipse:
                        CompileEllipseCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawDotGrid:
                        CompileDotGridCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawDeviceDotGrid:
                        CompileDeviceDotGridCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawCircle:
                        CompileCircleCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawRoundedRect:
                        CompileRoundedRectCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawBezier:
                        CompileBezierCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawCubicBezier:
                        CompileCubicBezierCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawPolyline:
                        CompilePolylineCommand(context, cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawSpline:
                        CommitStaticDrawCalls();
                        {
                            var pipeline = GetExtension(CompositorBuiltInExtensions.Spline);
                            if (pipeline != null)
                            {
                                var localCmd = cmd;
                                pipeline.Compile(this, context, activeTransform, ref localCmd);
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = CompositorBuiltInExtensions.Spline,
                                    Pen = cmd.Pen,
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart)
                                });
                            }
                        }
                        pendingVectorStart = (uint)_vectorIndicesList.Count;
                        pendingTextStart = (uint)_textVerticesList.Count;
                        break;
                    case RenderCommandType.DrawExtension:
                        {
                            var pipeline = GetExtension(cmd.ExtensionId);
                            if (pipeline != null)
                            {
                                CommitStaticDrawCalls();
                                var localCmd = cmd;
                                var compileTransform = ResolveStaticExtensionCompileTransform(
                                    localCmd.ExtensionId,
                                    activeTransform,
                                    localCmd.Transform);
                                pipeline.Compile(this, context, compileTransform, ref localCmd);
                                var cmdTransform = localCmd.Transform;
                                if (cmdTransform == default || cmdTransform == new Matrix4x4())
                                {
                                    cmdTransform = Matrix4x4.Identity;
                                }
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = localCmd.ExtensionId,
                                    IntParam = localCmd.IntParam,
                                    FloatParam = localCmd.FloatParam,
                                    DataParam = localCmd.DataParam,
                                    Texture = localCmd.Texture,
                                    TextureSamplingMode = localCmd.TextureSamplingMode,
                                    HasImageEffect = localCmd.HasImageEffect,
                                    ImageEffect = localCmd.ResolveImageEffect(context),
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart),
                                    DoubleBufferOffset = localCmd.DoubleBufferOffset,
                                    DoubleBufferCount = localCmd.DoubleBufferCount,
                                    WeightBufferOffset = localCmd.WeightBufferOffset,
                                    WeightBufferCount = localCmd.WeightBufferCount,
                                    FloatBufferOffset = localCmd.FloatBufferOffset,
                                    FloatBufferCount = localCmd.FloatBufferCount,
                                    StaticBuffer = localCmd.StaticBuffer,
                                    Brush = localCmd.Brush,
                                    Pen = localCmd.Pen,
                                    Path = localCmd.Path,
                                    Transform = Matrix4x4.Identity * cmdTransform,
                                    LineThicknessOrRadius = localCmd.RadiusX,
                                    Scale = localCmd.Scale,
                                    Translate = localCmd.Translate,
                                    Color = ResolveDrawCallBrushColor(localCmd.Brush),
                                    ClipRect = _activeClipRect,
                                    MaskTexture = _maskStack.Count > 0 ? _maskStack.Peek().Texture : null,
                                    MaskBindGroupOverride = GetActiveMaskBindGroupOverride(),
                                    BlendMode = _activeBlendMode
                                });
                                pendingVectorStart = (uint)_vectorIndicesList.Count;
                                pendingTextStart = (uint)_textVerticesList.Count;
                            }
                        }
                        break;
                    case RenderCommandType.FillTriangle:
                        CompileFillTriangleCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawVertexMesh:
                        CompileVertexMeshCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawPointBatch:
                        CompilePointBatchCommand(context, cmd, activeTransform);
                        break;
                    case RenderCommandType.FillQuad:
                        CompileFillQuadCommand(cmd, activeTransform);
                        break;
                    case RenderCommandType.DrawGpuLineSeries:
                        CommitStaticDrawCalls();
                        {
                            var pipeline = GetExtension(CompositorBuiltInExtensions.GpuLineSeries);
                            if (pipeline != null)
                            {
                                var localCmd = cmd;
                                pipeline.Compile(this, context, Matrix4x4.Identity, ref localCmd);
                                var cmdTransform = localCmd.Transform;
                                if (cmdTransform == default || cmdTransform == new Matrix4x4())
                                {
                                    cmdTransform = Matrix4x4.Identity;
                                }
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = CompositorBuiltInExtensions.GpuLineSeries,
                                    LineThicknessOrRadius = cmd.RadiusX,
                                    Brush = cmd.Brush,
                                    Scale = cmd.Scale,
                                    Translate = cmd.Translate,
                                    StaticBuffer = localCmd.StaticBuffer,
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart),
                                    Transform = Matrix4x4.Identity * cmdTransform,
                                    Color = ResolveDrawCallBrushColor(localCmd.Brush),
                                    ClipRect = _activeClipRect
                                });
                            }
                        }
                        pendingVectorStart = (uint)_vectorIndicesList.Count;
                        pendingTextStart = (uint)_textVerticesList.Count;
                        break;
                    case RenderCommandType.DrawGpuScatterSeries:
                        CommitStaticDrawCalls();
                        {
                            var pipeline = GetExtension(CompositorBuiltInExtensions.GpuScatterSeries);
                            if (pipeline != null)
                            {
                                var localCmd = cmd;
                                pipeline.Compile(this, context, Matrix4x4.Identity, ref localCmd);
                                var cmdTransform = localCmd.Transform;
                                if (cmdTransform == default || cmdTransform == new Matrix4x4())
                                {
                                    cmdTransform = Matrix4x4.Identity;
                                }
                                staticDrawCallList.Add(new CompositorDrawCall
                                {
                                    Type = DrawCallType.Extension,
                                    ExtensionId = CompositorBuiltInExtensions.GpuScatterSeries,
                                    LineThicknessOrRadius = cmd.RadiusX,
                                    Brush = cmd.Brush,
                                    Scale = cmd.Scale,
                                    Translate = cmd.Translate,
                                    StaticBuffer = localCmd.StaticBuffer,
                                    PointBufferOffset = (int)pendingVectorStart,
                                    PointBufferCount = (int)((uint)_vectorIndicesList.Count - pendingVectorStart),
                                    Transform = Matrix4x4.Identity * cmdTransform,
                                    Color = ResolveDrawCallBrushColor(localCmd.Brush),
                                    ClipRect = _activeClipRect
                                });
                            }
                        }
                        pendingVectorStart = (uint)_vectorIndicesList.Count;
                        pendingTextStart = (uint)_textVerticesList.Count;
                        break;
                    case RenderCommandType.DrawPicture:
                        CompilePicture(cmd.Picture, activeTransform);
                        break;
                }

                _useGpuTransformsActive = savedUseGpuTransformsActive;
            }
            for (int i = 0; i < _vectorVerticesList.Count; i++)
            {
                var v = _vectorVerticesList[i];
                v.ShapeType += 200f;
                _vectorVerticesList[i] = v;
            }
            for (int i = 0; i < _textVerticesList.Count; i++)
            {
                var v = _textVerticesList[i];
                v.ScaleBoldItalicUseMvp.W = ForceTextUseMvp(v.ScaleBoldItalicUseMvp.W);
                _textVerticesList[i] = v;
            }

            CommitStaticDrawCalls();

            GpuPicture nativeSourcePicture = context.CreatePictureSnapshot();
            DxfStaticBuffer staticBuffer;
            try
            {
                staticBuffer = new DxfStaticBuffer(
                    _context,
                    _vectorVerticesList.ToArray(),
                    _vectorIndicesList.ToArray(),
                    _textVerticesList.ToArray(),
                    retainedGlyphBuilder.GetRecords(),
                    retainedGlyphBuilder.GetSegments(),
                    retainedGlyphBuilder.GetInstances(),
                    _activeBrushes.ToArray(),
                    _activeGradientStops.ToArray(),
                    staticDrawCallList.ToArray(),
                    nativeSourcePicture,
                    staticZoom);
            }
            catch
            {
                nativeSourcePicture.Dispose();
                throw;
            }

            staticBuffer.TextRecords = _compiledTextRecords.ToArray();

            lock (_registeredExtensions)
            {
                var extensionCount = _registeredExtensions.Count;
                for (var extensionIndex = 0; extensionIndex < extensionCount; extensionIndex++)
                {
                    var ext = _registeredExtensions[extensionIndex];
                    ext.EndStaticCompile(this, ActiveCompilationContext, staticBuffer);
                }
            }

            staticBuffer.InitializeBindGroups(
                _vectorUniformBindGroupLayout,
                _vectorUniformBindGroupLayoutOffscreen,
                _textUniformBindGroupLayout,
                _textUniformBindGroupLayoutOffscreen,
                _retainedGlyphBindGroupLayout
            );

            return staticBuffer;
        }
        finally
        {
            _atlas.EndBatch();
            ActiveCompilationContext = null;

            // Restore dynamic lists and states
            RestoreList(_vectorVerticesList, dxfSavedVectorVertices, dxfSavedVectorVerticesCount);
            RestoreList(_vectorIndicesList, dxfSavedVectorIndices, dxfSavedVectorIndicesCount);
            RestoreList(_textVerticesList, dxfSavedTextVertices, dxfSavedTextVerticesCount);
            RestoreList(_textureVerticesList, dxfSavedTextureVertices, dxfSavedTextureVerticesCount);
            RestoreList(_textureIndicesList, dxfSavedTextureIndices, dxfSavedTextureIndicesCount);
            RestoreList(_drawCalls, dxfSavedDrawCalls, dxfSavedDrawCallsCount);
            RestoreList(_activeBrushes, dxfSavedActiveBrushes, dxfSavedActiveBrushesCount);
            RebuildActiveBrushIndex();
            RestoreList(_activeGradientStops, dxfSavedActiveGradientStops, dxfSavedActiveGradientStopsCount);
            RestoreList(_compiledTextRecords, dxfSavedCompiledTextRecords, dxfSavedCompiledTextRecordsCount);

            _activeClipRect = dxfSavedActiveClipRect;
            RestoreStack(ref _clipStack, dxfSavedClipStack, dxfSavedClipStackCount);
            RestoreClipScopeStack(dxfSavedClipScopeIsGeometryMask, dxfSavedClipScopeIsGeometryMaskCount);

            RestoreStack(ref _opacityStack, dxfSavedOpacityStack, dxfSavedOpacityStackCount);
            _activeOpacity = dxfSavedActiveOpacity;

            _pendingVectorStart = dxfSavedPendingVectorStart;
            _pendingTextStart = dxfSavedPendingTextStart;
            _currentBatchType = dxfSavedCurrentBatchType;

            _useGpuTransformsActive = dxfSavedUseGpuTransformsActive;
            _cameraViewMatrix = dxfSavedCameraViewMatrix;
            _hasGpuTransformsInFrame = dxfSavedHasGpuTransformsInFrame;
            _gpuTransformsCameraView = dxfSavedGpuTransformsCameraView;

            RestoreStack(ref _blendModeStack, dxfSavedBlendModeStack, dxfSavedBlendModeStackCount);
            _activeBlendMode = dxfSavedActiveBlendMode;

            RestoreStack(ref _maskStack, dxfSavedMaskStack, dxfSavedMaskStackCount);

            ReturnMaskRenderPassDrawCallLists();
            RestoreList(_maskRenderPasses, dxfSavedMaskRenderPasses, dxfSavedMaskRenderPassesCount);

            RestoreList(_masksToReturnToPool, dxfSavedMasksToReturnToPool, dxfSavedMasksToReturnToPoolCount);

            ReturnStackSnapshot(dxfSavedClipStack, dxfSavedClipStackCount);
            ReturnStackSnapshot(dxfSavedClipScopeIsGeometryMask, dxfSavedClipScopeIsGeometryMaskCount);
            ReturnStackSnapshot(dxfSavedOpacityStack, dxfSavedOpacityStackCount);
            ReturnStackSnapshot(dxfSavedBlendModeStack, dxfSavedBlendModeStackCount);
            ReturnStackSnapshot(dxfSavedMaskStack, dxfSavedMaskStackCount);
            ReturnListSnapshot(dxfSavedVectorVertices, dxfSavedVectorVerticesCount);
            ReturnListSnapshot(dxfSavedVectorIndices, dxfSavedVectorIndicesCount);
            ReturnListSnapshot(dxfSavedTextVertices, dxfSavedTextVerticesCount);
            ReturnListSnapshot(dxfSavedTextureVertices, dxfSavedTextureVerticesCount);
            ReturnListSnapshot(dxfSavedTextureIndices, dxfSavedTextureIndicesCount);
            ReturnListSnapshot(dxfSavedDrawCalls, dxfSavedDrawCallsCount);
            ReturnListSnapshot(dxfSavedActiveBrushes, dxfSavedActiveBrushesCount);
            ReturnListSnapshot(dxfSavedActiveGradientStops, dxfSavedActiveGradientStopsCount);
            ReturnListSnapshot(dxfSavedCompiledTextRecords, dxfSavedCompiledTextRecordsCount);
            ReturnListSnapshot(dxfSavedMaskRenderPasses, dxfSavedMaskRenderPassesCount);
            ReturnListSnapshot(dxfSavedMasksToReturnToPool, dxfSavedMasksToReturnToPoolCount);
            if (staticDrawCalls != null)
            {
                ReturnDrawCallList(staticDrawCalls);
            }
        }
    }

    public void RecompileStaticText(DxfStaticBuffer staticBuffer, float staticZoom)
    {
        var savedTextVertices = RentListSnapshot(_textVerticesList, out var savedTextVerticesCount);
        var savedDrawCalls = RentListSnapshot(_drawCalls, out var savedDrawCallsCount);
        var savedPendingTextStart = _pendingTextStart;
        var savedCurrentBatchType = _currentBatchType;
        var savedActiveOpacity = _activeOpacity;

        _textVerticesList.Clear();
        _drawCalls.Clear();
        _pendingTextStart = 0;
        _currentBatchType = BatchType.None;
        _activeOpacity = 1.0f;

        ActiveCompilationContext = new StaticCompilationContext { StaticZoom = staticZoom, IsRecompiling = true };

        try
        {
            _atlas.BeginBatch();
            var textRecords = staticBuffer.TextRecords;
            for (var recordIndex = 0; recordIndex < textRecords.Length; recordIndex++)
            {
                var record = textRecords[recordIndex];
                if (record.Command.Type == RenderCommandType.DrawHintedGlyphs)
                    CompileHintedGlyphCommand(record.Command, record.Transform);
                else
                    CompileTextCommand(record.Command, null, record.Transform);
            }

            for (int i = 0; i < _textVerticesList.Count; i++)
            {
                var v = _textVerticesList[i];
                v.ScaleBoldItalicUseMvp.W = ForceTextUseMvp(v.ScaleBoldItalicUseMvp.W);
                _textVerticesList[i] = v;
            }

            staticBuffer.UpdateTextBuffer(CollectionsMarshal.AsSpan(_textVerticesList));
        }
        finally
        {
            _atlas.EndBatch();
            ActiveCompilationContext = null;

            RestoreList(_textVerticesList, savedTextVertices, savedTextVerticesCount);
            RestoreList(_drawCalls, savedDrawCalls, savedDrawCallsCount);
            _pendingTextStart = savedPendingTextStart;
            _currentBatchType = savedCurrentBatchType;
            _activeOpacity = savedActiveOpacity;
            ReturnListSnapshot(savedTextVertices, savedTextVerticesCount);
            ReturnListSnapshot(savedDrawCalls, savedDrawCallsCount);
        }
    }

    private static Matrix4x4 ResolveStaticExtensionCompileTransform(
        int extensionId,
        in Matrix4x4 activeTransform,
        in Matrix4x4 commandTransform)
    {
        return extensionId switch
        {
            // ACIS owns a model transform as part of its typed payload.
            CompositorBuiltInExtensions.AcisSolid => commandTransform == default
                ? Matrix4x4.Identity
                : commandTransform,
            // These pipelines bake the supplied transform into generated vertices;
            // their render methods do not consume CompositorDrawCall.Transform.
            CompositorBuiltInExtensions.Spline or
            CompositorBuiltInExtensions.Hatch or
            CompositorBuiltInExtensions.Line3D or
            CompositorBuiltInExtensions.ImageEffect or
            CompositorBuiltInExtensions.ShaderToy or
            CompositorBuiltInExtensions.WpfShaderEffect or
            CompositorBuiltInExtensions.BackdropMaterial => activeTransform,
            // StaticDxf and GPU series defer transforms to rendering. Unknown
            // extensions retain the established identity compile contract.
            _ => Matrix4x4.Identity
        };
    }

    internal unsafe void DrawStaticDxfBuffer(
        RenderPassEncoder* pass,
        object staticBufferObj,
        Matrix4x4 placementTransform,
        bool isOffscreen,
        GpuTexture? maskTexture = null,
        nint maskBindGroupOverride = 0,
        GpuBlendMode blendMode = GpuBlendMode.SrcOver)
    {
        if (staticBufferObj is not DxfStaticBuffer sb) return;
        using var renderLease = sb.AcquireRenderLease();
        if (!renderLease.IsAcquired) return;

        sb.PrepareViewport(
            _currentProjection,
            placementTransform,
            new Vector2(_currentWidth, _currentHeight),
            _currentDpiScale);

        var currentType = DrawCallType.StaticDxf;
        var maskBg = maskBindGroupOverride != 0
            ? (BindGroup*)maskBindGroupOverride
            : GetMaskBindGroup(maskTexture, isOffscreen);
        bool hasMask =
            maskTexture != null ||
            maskBindGroupOverride != 0;

        var drawCalls = sb.DrawCalls;
        for (var drawCallIndex = 0; drawCallIndex < drawCalls.Length; drawCallIndex++)
        {
            var dc = drawCalls[drawCallIndex];
            if (dc.Type == DrawCallType.Vector)
            {
                if (currentType != DrawCallType.Vector)
                {
                    var pipeline = GetPipeline(
                        DrawCallType.Vector,
                        blendMode,
                        isOffscreen,
                        hasMask: hasMask);
                    var uniformBg = isOffscreen ? sb.UniformBindGroupOffscreen : sb.UniformBindGroup;
                    var pathAtlasBg = isOffscreen ? _pathAtlasBindGroupOffscreen : _pathAtlasBindGroup;

                    _context.Api.RenderPassEncoderSetPipeline(pass, pipeline);
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 0, uniformBg, 0, null);
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 1, pathAtlasBg, 0, null);
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBg, 0, null);

                    if (sb.VertexBuffer != null && sb.IndexBuffer != null)
                    {
                        var buffer = sb.VertexBuffer.BufferPtr;
                        _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, 0, sb.VertexBuffer.Size);
                        _context.Api.RenderPassEncoderSetIndexBuffer(pass, sb.IndexBuffer.BufferPtr, IndexFormat.Uint32, 0, sb.IndexBuffer.Size);
                    }
                    currentType = DrawCallType.Vector;
                }
                _context.Api.RenderPassEncoderDrawIndexed(pass, dc.IndexCount, 1, dc.IndexStart, 0, 0);
            }
            else if (dc.Type == DrawCallType.Text)
            {
                if (currentType != DrawCallType.Text)
                {
                    var pipeline = GetPipeline(
                        DrawCallType.Text,
                        blendMode,
                        isOffscreen,
                        hasMask: hasMask);
                    var uniformBg = isOffscreen ? sb.TextUniformBindGroupOffscreen : sb.TextUniformBindGroup;
                    var atlasBg = isOffscreen ? _atlasBindGroupOffscreen : _atlasBindGroup;

                    _context.Api.RenderPassEncoderSetPipeline(pass, pipeline);
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 0, uniformBg, 0, null);
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 1, atlasBg, 0, null);
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBg, 0, null);

                    currentType = DrawCallType.Text;
                }

                if (sb.TextVertexBuffer != null)
                {
                    var buffer = sb.TextVertexBuffer.BufferPtr;
                    var textVertexOffset = (ulong)dc.IndexStart * GlyphInstanceStride;
                    var textVertexSize = (ulong)dc.IndexCount * GlyphInstanceStride;
                    _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, textVertexOffset, textVertexSize);
                    _context.Api.RenderPassEncoderDraw(pass, 6, dc.IndexCount, 0, 0);
                }
            }
            else if (dc.Type == DrawCallType.Extension)
            {
                var pipeline = GetExtension(dc.ExtensionId);
                if (pipeline != null)
                {
                    if (pipeline is ProGPU.Scene.Extensions.SplineExtensionPipeline)
                    {
                        if (currentType != DrawCallType.Vector)
                        {
                            var vectorPipeline = GetPipeline(
                                DrawCallType.Vector,
                                blendMode,
                                isOffscreen,
                                hasMask: hasMask);
                            var uniformBg = isOffscreen ? sb.UniformBindGroupOffscreen : sb.UniformBindGroup;
                            var pathAtlasBg = isOffscreen ? _pathAtlasBindGroupOffscreen : _pathAtlasBindGroup;

                            _context.Api.RenderPassEncoderSetPipeline(pass, vectorPipeline);
                            _context.Api.RenderPassEncoderSetBindGroup(pass, 0, uniformBg, 0, null);
                            _context.Api.RenderPassEncoderSetBindGroup(pass, 1, pathAtlasBg, 0, null);
                            _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBg, 0, null);

                            if (sb.VertexBuffer != null && sb.IndexBuffer != null)
                            {
                                var buffer = sb.VertexBuffer.BufferPtr;
                                _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, 0, sb.VertexBuffer.Size);
                                _context.Api.RenderPassEncoderSetIndexBuffer(pass, sb.IndexBuffer.BufferPtr, IndexFormat.Uint32, 0, sb.IndexBuffer.Size);
                            }
                            currentType = DrawCallType.Vector;
                        }
                        if (dc.PointBufferCount > 0)
                        {
                            _context.Api.RenderPassEncoderDrawIndexed(pass, (uint)dc.PointBufferCount, 1, (uint)dc.PointBufferOffset, 0, 0);
                        }
                    }
                    else
                    {
                        var localDc = dc;
                        if (localDc.StaticBuffer == null)
                        {
                            localDc.StaticBuffer = sb;
                        }
                        pipeline.Render(this, pass, isOffscreen, in localDc);
                        currentType = DrawCallType.Extension;
                    }
                }
            }
        }

        if (sb.RetainedGlyphInstanceCount > 0 &&
            sb.RetainedGlyphBindGroup != null &&
            sb.RetainedGlyphInstanceBuffer != null)
        {
            var retainedGlyphPipeline = GetRetainedGlyphPipeline(blendMode, isOffscreen);
            _context.Api.RenderPassEncoderSetPipeline(pass, retainedGlyphPipeline);
            _context.Api.RenderPassEncoderSetBindGroup(pass, 0, sb.RetainedGlyphBindGroup, 0, null);
            _context.Api.RenderPassEncoderSetBindGroup(pass, 1, maskBg, 0, null);
            _context.Api.RenderPassEncoderDraw(pass, 6, sb.RetainedGlyphInstanceCount, 0, 0);
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct LineVsUniforms
    {
        public Matrix4x4 Transform;
        public Vector2 CanvasSize;
        public float DevicePixelRatio;
        public float LineWidthCssPx;
        public Vector2 Scale;
        public Vector2 Translate;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ScatterVsUniforms
    {
        public Matrix4x4 Transform;
        public Vector2 ViewportPx;
        public Vector2 Pad0;
        public Vector2 Scale;
        public Vector2 Translate;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ChartFsUniforms
    {
        public Vector4 Color;
    }

    private void CompileGpuLineSeriesCommand(IRenderDataProvider? provider, RenderCommand cmd, Matrix4x4 transform)
    {
        CommitPendingDrawCalls();
        object? staticBuffer = cmd.StaticBuffer;
        if (staticBuffer == null)
        {
            object? cacheKey = null;
            ReadOnlySpan<float> floatsSpan = default;
            int pointsCount = cmd.GpuPointsCount;

            if (cmd.SeriesCacheKey != null)
            {
                cacheKey = cmd.SeriesCacheKey;
            }
            else if (provider is GpuPicture picture)
            {
                cacheKey = picture.FloatBuffer;
            }
            else if (cmd.GpuPoints != null)
            {
                cacheKey = cmd.GpuPoints;
            }

            if (provider != null)
            {
                floatsSpan = provider.GetFloats(cmd.FloatBufferOffset, cmd.FloatBufferCount);
            }
            else if (cmd.GpuPoints != null)
            {
                floatsSpan = cmd.GpuPoints;
            }

            if (cacheKey != null)
            {
                if (!_dynamicGpuBufferCache.TryGetValue(cacheKey, out var cachedBuffer))
                {
                    cachedBuffer = new GpuSeriesBuffer();
                    _dynamicGpuBufferCache.Add(cacheKey, cachedBuffer);
                }

                int requiredLength = pointsCount * 2;
                bool needsUpload =
                    !cachedBuffer.IsOwnedBy(_context) ||
                    cachedBuffer.PointsCount != pointsCount ||
                    cachedBuffer.Buffer == null;

                if (!needsUpload)
                {
                    if (cachedBuffer.CachedInterleaved == null || cachedBuffer.CachedInterleaved.Length < requiredLength)
                    {
                        needsUpload = true;
                    }
                    else
                    {
                        var cachedSpan = new ReadOnlySpan<float>(cachedBuffer.CachedInterleaved, 0, requiredLength);
                        if (!floatsSpan.Slice(0, requiredLength).SequenceEqual(cachedSpan))
                        {
                            needsUpload = true;
                        }
                    }
                }

                if (needsUpload)
                {
                    if (cachedBuffer.CachedInterleaved == null || cachedBuffer.CachedInterleaved.Length < requiredLength)
                    {
                        cachedBuffer.CachedInterleaved = new float[requiredLength];
                    }
                    floatsSpan.Slice(0, requiredLength).CopyTo(cachedBuffer.CachedInterleaved);
                    cachedBuffer.Upload(cachedBuffer.CachedInterleaved.AsSpan(0, requiredLength), pointsCount);
                }
                staticBuffer = cachedBuffer;
            }
            else if (!floatsSpan.IsEmpty)
            {
                // Uncached fallback path: upload direct
                var tempBuffer = new GpuSeriesBuffer();
                tempBuffer.Upload(floatsSpan.Slice(0, pointsCount * 2), pointsCount);
                staticBuffer = tempBuffer;
            }
        }

        _drawCalls.Add(new CompositorDrawCall
        {
            Type = DrawCallType.ChartLine,
            StaticBuffer = staticBuffer,
            Transform = transform,
            LineThicknessOrRadius = cmd.RadiusX,
            Color = ResolveDrawCallBrushColor(cmd.Brush),
            Scale = cmd.Scale,
            Translate = cmd.Translate,
            ClipRect = _activeClipRect
        });
        _pendingVectorStart = (uint)_vectorIndicesList.Count;
        _pendingTextStart = (uint)_textVerticesList.Count;
    }

    private void CompileGpuScatterSeriesCommand(IRenderDataProvider? provider, RenderCommand cmd, Matrix4x4 transform)
    {
        CommitPendingDrawCalls();
        object? staticBuffer = cmd.StaticBuffer;
        if (staticBuffer == null)
        {
            object? cacheKey = null;
            ReadOnlySpan<float> floatsSpan = default;
            int pointsCount = cmd.GpuPointsCount;

            if (cmd.SeriesCacheKey != null)
            {
                cacheKey = cmd.SeriesCacheKey;
            }
            else if (provider is GpuPicture picture)
            {
                cacheKey = picture.FloatBuffer;
            }
            else if (cmd.GpuPoints != null)
            {
                cacheKey = cmd.GpuPoints;
            }

            if (provider != null)
            {
                floatsSpan = provider.GetFloats(cmd.FloatBufferOffset, cmd.FloatBufferCount);
            }
            else if (cmd.GpuPoints != null)
            {
                floatsSpan = cmd.GpuPoints;
            }

            if (cacheKey != null)
            {
                if (!_dynamicGpuBufferCache.TryGetValue(cacheKey, out var cachedBuffer))
                {
                    cachedBuffer = new GpuSeriesBuffer();
                    _dynamicGpuBufferCache.Add(cacheKey, cachedBuffer);
                }

                int requiredLength = pointsCount * 3;
                bool needsUpload =
                    !cachedBuffer.IsOwnedBy(_context) ||
                    cachedBuffer.PointsCount != pointsCount ||
                    cachedBuffer.Buffer == null;

                if (!needsUpload)
                {
                    if (cachedBuffer.CachedInterleaved == null || cachedBuffer.CachedInterleaved.Length < requiredLength)
                    {
                        needsUpload = true;
                    }
                    else
                    {
                        // Check if incoming was originally 2D coords but we expand to 3D by adding radius
                        bool isOriginally2D = floatsSpan.Length == pointsCount * 2;
                        if (isOriginally2D)
                        {
                            float radiusVal = cmd.RadiusX;
                            if (cachedBuffer.CachedInterleaved[2] != radiusVal)
                            {
                                needsUpload = true;
                            }
                            else
                            {
                                for (int i = 0; i < pointsCount; i++)
                                {
                                    if (floatsSpan[i * 2] != cachedBuffer.CachedInterleaved[i * 3] ||
                                        floatsSpan[i * 2 + 1] != cachedBuffer.CachedInterleaved[i * 3 + 1])
                                    {
                                        needsUpload = true;
                                        break;
                                    }
                                }
                            }
                        }
                        else
                        {
                            var cachedSpan = new ReadOnlySpan<float>(cachedBuffer.CachedInterleaved, 0, requiredLength);
                            if (!floatsSpan.Slice(0, requiredLength).SequenceEqual(cachedSpan))
                            {
                                needsUpload = true;
                            }
                        }
                    }
                }

                if (needsUpload)
                {
                    if (cachedBuffer.CachedInterleaved == null || cachedBuffer.CachedInterleaved.Length < requiredLength)
                    {
                        cachedBuffer.CachedInterleaved = new float[requiredLength];
                    }

                    bool isOriginally2D = floatsSpan.Length == pointsCount * 2;
                    if (isOriginally2D)
                    {
                        float radiusVal = cmd.RadiusX;
                        int srcIdx = 0;
                        int destIdx = 0;
                        for (int i = 0; i < pointsCount; i++)
                        {
                            cachedBuffer.CachedInterleaved[destIdx++] = floatsSpan[srcIdx++];
                            cachedBuffer.CachedInterleaved[destIdx++] = floatsSpan[srcIdx++];
                            cachedBuffer.CachedInterleaved[destIdx++] = radiusVal;
                        }
                    }
                    else
                    {
                        floatsSpan.Slice(0, requiredLength).CopyTo(cachedBuffer.CachedInterleaved);
                    }

                    cachedBuffer.Upload(cachedBuffer.CachedInterleaved.AsSpan(0, requiredLength), pointsCount);
                }
                staticBuffer = cachedBuffer;
            }
            else if (!floatsSpan.IsEmpty)
            {
                // Uncached fallback path: upload direct
                var tempBuffer = new GpuSeriesBuffer();
                bool isOriginally2D = floatsSpan.Length == pointsCount * 2;
                if (isOriginally2D)
                {
                    var array = ArrayPool<float>.Shared.Rent(pointsCount * 3);
                    float radiusVal = cmd.RadiusX;
                    int srcIdx = 0;
                    int destIdx = 0;
                    try
                    {
                        for (int i = 0; i < pointsCount; i++)
                        {
                            array[destIdx++] = floatsSpan[srcIdx++];
                            array[destIdx++] = floatsSpan[srcIdx++];
                            array[destIdx++] = radiusVal;
                        }

                        tempBuffer.Upload(array.AsSpan(0, pointsCount * 3), pointsCount);
                    }
                    finally
                    {
                        ArrayPool<float>.Shared.Return(array);
                    }
                }
                else
                {
                    tempBuffer.Upload(floatsSpan.Slice(0, pointsCount * 3), pointsCount);
                }
                staticBuffer = tempBuffer;
            }
        }

        _drawCalls.Add(new CompositorDrawCall
        {
            Type = DrawCallType.ChartScatter,
            StaticBuffer = staticBuffer,
            Transform = transform,
            LineThicknessOrRadius = cmd.RadiusX,
            Color = ResolveDrawCallBrushColor(cmd.Brush),
            Scale = cmd.Scale,
            Translate = cmd.Translate,
            ClipRect = _activeClipRect
        });
        _pendingVectorStart = (uint)_vectorIndicesList.Count;
        _pendingTextStart = (uint)_textVerticesList.Count;
    }

    private unsafe void EnsureChartLinePipelines()
    {
        if (_chartLinePipeline != null &&
            _chartLinePipelineOffscreen != null &&
            _chartLineBindGroupLayout != null)
        {
            return;
        }

        ShaderModule* shader = _pipelineCache.GetOrCreateShader(
            "ChartLine",
            Shaders.ChartLineShader,
            "ChartLineShader");
        RenderPipeline* pipeline = _pipelineCache.GetOrCreateRenderPipeline(
            "ChartLine",
            shader,
            "vs_main",
            "fs_main",
            RenderFormat,
            PrimitiveTopology.TriangleList,
            Array.Empty<VertexBufferLayout>(),
            enableBlend: true,
            sampleCount: Options.PrimarySampleCount);
        RenderPipeline* offscreenPipeline = _pipelineCache.GetOrCreateRenderPipeline(
            "ChartLine_Offscreen",
            shader,
            "vs_main",
            "fs_main",
            RenderFormat,
            PrimitiveTopology.TriangleList,
            Array.Empty<VertexBufferLayout>(),
            enableBlend: true,
            sampleCount: 1);
        BindGroupLayout* bindGroupLayout =
            _context.Api.RenderPipelineGetBindGroupLayout(pipeline, 0);
        if (pipeline == null || offscreenPipeline == null || bindGroupLayout == null)
        {
            if (bindGroupLayout != null)
            {
                _context.QueueBindGroupLayoutDisposal((nint)bindGroupLayout);
            }

            throw new InvalidOperationException("Failed to create chart-line pipelines.");
        }

        _chartLinePipeline = pipeline;
        _chartLinePipelineOffscreen = offscreenPipeline;
        _chartLineBindGroupLayout = bindGroupLayout;
    }

    private unsafe void EnsureChartScatterPipelines()
    {
        if (_chartScatterPipeline != null &&
            _chartScatterPipelineOffscreen != null &&
            _chartScatterBindGroupLayout != null)
        {
            return;
        }

        ShaderModule* shader = _pipelineCache.GetOrCreateShader(
            "ChartScatter",
            Shaders.ChartScatterShader,
            "ChartScatterShader");
        Span<VertexAttribute> scatterAttrs = stackalloc VertexAttribute[2];
        scatterAttrs[0] = new VertexAttribute
        {
            Format = VertexFormat.Float32x2,
            Offset = 0,
            ShaderLocation = 0
        };
        scatterAttrs[1] = new VertexAttribute
        {
            Format = VertexFormat.Float32,
            Offset = 8,
            ShaderLocation = 1
        };

        fixed (VertexAttribute* scatterAttribsPtr = scatterAttrs)
        {
            Span<VertexBufferLayout> scatterVertexLayouts = stackalloc VertexBufferLayout[1];
            scatterVertexLayouts[0] = new VertexBufferLayout
            {
                ArrayStride = (uint)Unsafe.SizeOf<Vector3>(),
                StepMode = VertexStepMode.Instance,
                AttributeCount = 2,
                Attributes = scatterAttribsPtr
            };
            RenderPipeline* pipeline = _pipelineCache.GetOrCreateRenderPipeline(
                "ChartScatter",
                shader,
                scatterVertexLayouts,
                "vs_main",
                "fs_main",
                RenderFormat,
                PrimitiveTopology.TriangleList,
                enableBlend: true,
                sampleCount: Options.PrimarySampleCount);
            RenderPipeline* offscreenPipeline = _pipelineCache.GetOrCreateRenderPipeline(
                "ChartScatter_Offscreen",
                shader,
                scatterVertexLayouts,
                "vs_main",
                "fs_main",
                RenderFormat,
                PrimitiveTopology.TriangleList,
                enableBlend: true,
                sampleCount: 1);
            BindGroupLayout* bindGroupLayout =
                _context.Api.RenderPipelineGetBindGroupLayout(pipeline, 0);
            if (pipeline == null || offscreenPipeline == null || bindGroupLayout == null)
            {
                if (bindGroupLayout != null)
                {
                    _context.QueueBindGroupLayoutDisposal((nint)bindGroupLayout);
                }

                throw new InvalidOperationException("Failed to create chart-scatter pipelines.");
            }

            _chartScatterPipeline = pipeline;
            _chartScatterPipelineOffscreen = offscreenPipeline;
            _chartScatterBindGroupLayout = bindGroupLayout;
        }
    }

    private unsafe void RenderChartLine(RenderPassEncoder* pass, CompositorDrawCall dc, bool isOffscreen)
    {
        if (dc.StaticBuffer is not GpuSeriesBuffer seriesBuffer || seriesBuffer.Buffer == null || seriesBuffer.PointsCount < 2) return;
        EnsureChartLinePipelines();

        var wgpu = _context.Api;
        var device = _context.Device;

        if (seriesBuffer.VsUniformBuffer == null)
        {
            seriesBuffer.VsUniformBuffer = new GpuBuffer(_context, 96, BufferUsage.Uniform | BufferUsage.CopyDst, "ChartLine VS Uniforms");
        }
        if (seriesBuffer.FsUniformBuffer == null)
        {
            seriesBuffer.FsUniformBuffer = new GpuBuffer(_context, 16, BufferUsage.Uniform | BufferUsage.CopyDst, "ChartLine FS Uniforms");
        }

        var vsUniforms = new LineVsUniforms
        {
            Transform = dc.Transform * _currentProjection,
            CanvasSize = new Vector2(_currentWidth, _currentHeight),
            DevicePixelRatio = _currentDpiScale,
            LineWidthCssPx = dc.LineThicknessOrRadius,
            Scale = dc.Scale,
            Translate = dc.Translate
        };
        seriesBuffer.VsUniformBuffer.WriteSingle(vsUniforms);

        var fsUniforms = new ChartFsUniforms
        {
            Color = dc.Color
        };
        seriesBuffer.FsUniformBuffer.WriteSingle(fsUniforms);

        if (seriesBuffer.LineBindGroup == 0)
        {
            var entries = stackalloc BindGroupEntry[3];
            entries[0] = new BindGroupEntry
            {
                Binding = 0,
                Buffer = seriesBuffer.VsUniformBuffer.BufferPtr,
                Offset = 0,
                Size = 96
            };
            entries[1] = new BindGroupEntry
            {
                Binding = 1,
                Buffer = seriesBuffer.FsUniformBuffer.BufferPtr,
                Offset = 0,
                Size = 16
            };
            entries[2] = new BindGroupEntry
            {
                Binding = 2,
                Buffer = seriesBuffer.Buffer.BufferPtr,
                Offset = 0,
                Size = seriesBuffer.Buffer.Size
            };

            var bgDesc = new BindGroupDescriptor
            {
                Layout = _chartLineBindGroupLayout,
                EntryCount = 3,
                Entries = entries,
                Label = (byte*)SilkMarshal.StringToPtr("ChartLine BindGroup")
            };
            var bg = wgpu.DeviceCreateBindGroup(device, &bgDesc);
            SilkMarshal.Free((nint)bgDesc.Label);
            seriesBuffer.LineBindGroup = (nint)bg;
        }

        var pipeline = isOffscreen ? _chartLinePipelineOffscreen : _chartLinePipeline;
        wgpu.RenderPassEncoderSetPipeline(pass, pipeline);

        var lineBg = (BindGroup*)seriesBuffer.LineBindGroup;
        wgpu.RenderPassEncoderSetBindGroup(pass, 0, lineBg, 0, null);

        uint instanceCount = (uint)(seriesBuffer.PointsCount - 1);
        wgpu.RenderPassEncoderDraw(pass, 6, instanceCount, 0, 0);
    }

    private unsafe void RenderChartScatter(RenderPassEncoder* pass, CompositorDrawCall dc, bool isOffscreen)
    {
        if (dc.StaticBuffer is not GpuSeriesBuffer seriesBuffer || seriesBuffer.Buffer == null || seriesBuffer.PointsCount < 1) return;
        EnsureChartScatterPipelines();

        var wgpu = _context.Api;
        var device = _context.Device;

        if (seriesBuffer.VsUniformBuffer == null)
        {
            seriesBuffer.VsUniformBuffer = new GpuBuffer(_context, 96, BufferUsage.Uniform | BufferUsage.CopyDst, "ChartScatter VS Uniforms");
        }
        if (seriesBuffer.FsUniformBuffer == null)
        {
            seriesBuffer.FsUniformBuffer = new GpuBuffer(_context, 16, BufferUsage.Uniform | BufferUsage.CopyDst, "ChartScatter FS Uniforms");
        }

        var vsUniforms = new ScatterVsUniforms
        {
            Transform = dc.Transform * _currentProjection,
            ViewportPx = new Vector2(_currentWidth, _currentHeight),
            Pad0 = Vector2.Zero,
            Scale = dc.Scale,
            Translate = dc.Translate
        };
        seriesBuffer.VsUniformBuffer.WriteSingle(vsUniforms);

        var fsUniforms = new ChartFsUniforms
        {
            Color = dc.Color
        };
        seriesBuffer.FsUniformBuffer.WriteSingle(fsUniforms);

        if (seriesBuffer.ScatterBindGroup == 0)
        {
            var entries = stackalloc BindGroupEntry[2];
            entries[0] = new BindGroupEntry
            {
                Binding = 0,
                Buffer = seriesBuffer.VsUniformBuffer.BufferPtr,
                Offset = 0,
                Size = 96
            };
            entries[1] = new BindGroupEntry
            {
                Binding = 1,
                Buffer = seriesBuffer.FsUniformBuffer.BufferPtr,
                Offset = 0,
                Size = 16
            };

            var bgDesc = new BindGroupDescriptor
            {
                Layout = _chartScatterBindGroupLayout,
                EntryCount = 2,
                Entries = entries,
                Label = (byte*)SilkMarshal.StringToPtr("ChartScatter BindGroup")
            };
            var bg = wgpu.DeviceCreateBindGroup(device, &bgDesc);
            SilkMarshal.Free((nint)bgDesc.Label);
            seriesBuffer.ScatterBindGroup = (nint)bg;
        }

        var pipeline = isOffscreen ? _chartScatterPipelineOffscreen : _chartScatterPipeline;
        wgpu.RenderPassEncoderSetPipeline(pass, pipeline);

        var scatterBg = (BindGroup*)seriesBuffer.ScatterBindGroup;
        wgpu.RenderPassEncoderSetBindGroup(pass, 0, scatterBg, 0, null);

        var buffer = seriesBuffer.Buffer.BufferPtr;
        wgpu.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, 0, seriesBuffer.Buffer.Size);

        uint instanceCount = (uint)seriesBuffer.PointsCount;
        wgpu.RenderPassEncoderDraw(pass, 6, instanceCount, 0, 0);
    }

    private struct MaskRenderPassInfo
    {
        public GpuTexture MaskTexture;
        public GpuTexture? PreviousMaskTexture;
        public nint PreviousMaskBindGroupOverride;
        public MaskPixelBounds Bounds;
        public uint TargetWidth;
        public uint TargetHeight;
        public List<CompositorDrawCall> DrawCalls;
    }

    private readonly record struct MaskPixelBounds(uint X, uint Y, uint Width, uint Height)
    {
        public uint Right => X + Width;
        public uint Bottom => Y + Height;
    }

    private readonly record struct MaskTextureState(
        GpuTexture? Texture,
        MaskPixelBounds Bounds,
        MaskBindGroupResource? AnalyticResource);

    private sealed class MaskBindGroupResource
    {
        public required GpuBuffer SamplingBuffer { get; init; }
        public nint BindGroupPtr { get; init; }
        public MaskSamplingUniforms SamplingUniforms { get; set; }
    }

    private sealed class MaskRenderResource
    {
        public required GpuBuffer UniformBuffer { get; init; }
        public nint VectorUniformBindGroupPtr { get; set; }
        public nint TextUniformBindGroupPtr { get; set; }
        public nint TextureUniformBindGroupPtr { get; set; }
        public nint HintedGlyphPaintUniformBindGroupPtr { get; set; }
        public nint BrushBufferPtr { get; set; }
        public uint BrushBufferSize { get; set; }
        public nint GradientStopBufferPtr { get; set; }
        public uint GradientStopBufferSize { get; set; }
    }

    private GpuTexture RentMaskTexture(MaskPixelBounds bounds)
    {
        for (int i = 0; i < _maskTexturePool.Count; i++)
        {
            var tex = _maskTexturePool[i];
            if (!CanReuseMaskTexture(tex))
            {
                _maskTexturePool.RemoveAt(i);
                i--;
                continue;
            }

            if (tex.Width == bounds.Width && tex.Height == bounds.Height)
            {
                ConfigureMaskTextureBounds(tex, bounds);
                _maskTexturePool.RemoveAt(i);
                return tex;
            }
        }

        // A failed bounds/uniform setup must keep the actual texture owned.
        _maskTexturePool.EnsureCapacity(checked(_maskTexturePool.Count + 1));
        var texture = new GpuTexture(
            _context,
            bounds.Width,
            bounds.Height,
            TextureFormat.R8Unorm,
            TextureUsage.TextureBinding | TextureUsage.RenderAttachment | TextureUsage.CopyDst,
            "Geometry Mask Texture"
        );
        try { ConfigureMaskTextureBounds(texture, bounds); }
        catch
        {
            _maskTexturePool.Add(texture);
            throw;
        }
        return texture;
    }

    private GpuTexture GetMaskTexture(uint width, uint height)
    {
        return RentMaskTexture(new MaskPixelBounds(0, 0, width, height));
    }

    internal BindGroup* GetMaskBindGroup(GpuTexture? maskTexture, bool isOffscreen)
    {
        if (maskTexture == null)
        {
            return _dummyMaskBindGroup;
        }

        if (!CanReuseMaskTexture(maskTexture))
        {
            throw new ObjectDisposedException(nameof(GpuTexture), "Cannot bind a disposed or foreign-context mask texture.");
        }

        var samplingUniforms = GetMaskSamplingUniforms(maskTexture);
        var cache = _maskBindGroups;
        if (cache.TryGetValue(maskTexture, out var cachedResource))
        {
            if (!cachedResource.SamplingUniforms.Equals(samplingUniforms))
            {
                cachedResource.SamplingBuffer.WriteSingle(samplingUniforms);
                cachedResource.SamplingUniforms = samplingUniforms;
            }

            return (BindGroup*)cachedResource.BindGroupPtr;
        }

        var samplingBuffer = new GpuBuffer(
            _context,
            (uint)Marshal.SizeOf<MaskSamplingUniforms>(),
            BufferUsage.Uniform | BufferUsage.CopyDst,
            "Mask Sampling Uniform Buffer");
        samplingBuffer.WriteSingle(samplingUniforms);

        var maskEntries = stackalloc BindGroupEntry[3];
        maskEntries[0] = new BindGroupEntry { Binding = 0, Sampler = _atlasSampler };
        maskEntries[1] = new BindGroupEntry { Binding = 1, TextureView = maskTexture.ViewPtr };
        maskEntries[2] = new BindGroupEntry
        {
            Binding = 2,
            Buffer = samplingBuffer.BufferPtr,
            Offset = 0,
            Size = (uint)Marshal.SizeOf<MaskSamplingUniforms>()
        };

        var bgDescMask = new BindGroupDescriptor
        {
            Layout = _maskBindGroupLayout,
            EntryCount = 3,
            Entries = maskEntries
        };

        var bg = _context.Api.DeviceCreateBindGroup(_context.Device, &bgDescMask);
        if (bg == null)
        {
            samplingBuffer.Dispose();
            throw new InvalidOperationException("Failed to create mask BindGroup");
        }

        cache[maskTexture] = new MaskBindGroupResource
        {
            SamplingBuffer = samplingBuffer,
            BindGroupPtr = (nint)bg,
            SamplingUniforms = samplingUniforms
        };
        return bg;
    }

    internal static bool HasMask(in CompositorDrawCall drawCall) =>
        drawCall.MaskTexture != null ||
        drawCall.MaskBindGroupOverride != 0;

    internal BindGroup* GetDrawCallMaskBindGroup(
        in CompositorDrawCall drawCall,
        bool isOffscreen) =>
        drawCall.MaskBindGroupOverride != 0
            ? (BindGroup*)drawCall.MaskBindGroupOverride
            : GetMaskBindGroup(
                drawCall.MaskTexture,
                isOffscreen);

    private MaskBindGroupResource RentAnalyticMaskResource(
        MaskSamplingUniforms samplingUniforms)
    {
        int lastIndex = _analyticMaskResourcePool.Count - 1;
        if (lastIndex >= 0)
        {
            MaskBindGroupResource resource =
                _analyticMaskResourcePool[lastIndex];
            _analyticMaskResourcePool.RemoveAt(lastIndex);
            resource.SamplingBuffer.WriteSingle(samplingUniforms);
            resource.SamplingUniforms = samplingUniforms;
            return resource;
        }

        var samplingBuffer = new GpuBuffer(
            _context,
            (uint)Marshal.SizeOf<MaskSamplingUniforms>(),
            BufferUsage.Uniform | BufferUsage.CopyDst,
            "Analytic Mask Sampling Uniform Buffer");
        samplingBuffer.WriteSingle(samplingUniforms);

        var entries = stackalloc BindGroupEntry[3];
        entries[0] = new BindGroupEntry
        {
            Binding = 0,
            Sampler = _atlasSampler
        };
        entries[1] = new BindGroupEntry
        {
            Binding = 1,
            TextureView = _dummyMaskTexture!.ViewPtr
        };
        entries[2] = new BindGroupEntry
        {
            Binding = 2,
            Buffer = samplingBuffer.BufferPtr,
            Offset = 0,
            Size = (uint)Marshal.SizeOf<MaskSamplingUniforms>()
        };
        var descriptor = new BindGroupDescriptor
        {
            Layout = _maskBindGroupLayout,
            EntryCount = 3,
            Entries = entries
        };
        BindGroup* bindGroup = _context.Api.DeviceCreateBindGroup(
            _context.Device,
            &descriptor);
        if (bindGroup == null)
        {
            samplingBuffer.Dispose();
            throw new InvalidOperationException(
                "Failed to create analytic mask bind group.");
        }

        return new MaskBindGroupResource
        {
            SamplingBuffer = samplingBuffer,
            BindGroupPtr = (nint)bindGroup,
            SamplingUniforms = samplingUniforms
        };
    }

    private void ReturnAnalyticMaskResourcesToPool()
    {
        if (_analyticMasksToReturnToPool.Count == 0)
        {
            return;
        }

        _analyticMaskResourcePool.AddRange(
            _analyticMasksToReturnToPool);
        _analyticMasksToReturnToPool.Clear();

        int retentionLimit = Math.Min(
            Options.MaximumPooledMaskTextures,
            Math.Max(2, _maskTextureRetentionLimit));
        int excess =
            _analyticMaskResourcePool.Count - retentionLimit;
        for (int index = 0; index < excess; index++)
        {
            MaskBindGroupResource resource =
                _analyticMaskResourcePool[0];
            _analyticMaskResourcePool.RemoveAt(0);
            DisposeMaskBindGroupResource(resource);
        }
    }

    private void ReleaseCompiledSceneAnalyticMaskResources()
    {
        if (_compiledSceneAnalyticMaskResources.Count == 0)
        {
            return;
        }

        _analyticMaskResourcePool.AddRange(
            _compiledSceneAnalyticMaskResources);
        _compiledSceneAnalyticMaskResources.Clear();
    }

    private void ReleaseCompiledRenderBundle()
    {
        if (_compiledRenderBundle == null)
        {
            _compiledRenderBundleDrawCallCount = 0;
            return;
        }

        ((IWebGpuRenderBundleApi)_context.Api)
            .RenderBundleRelease(_compiledRenderBundle);
        _compiledRenderBundle = null;
        _compiledRenderBundleDrawCallCount = 0;
    }

    private void ReleaseCompiledSceneRetainedResources()
    {
        try { RetainedResourceLease.DisposeAll(_compiledSceneRetainedResources); }
        finally { _compiledSceneRetainedResources.Clear(); }
    }

    private void ReleaseAllRetainedResources()
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? firstFailure = null;
        try { ReleaseFrameRetainedResources(); }
        catch (Exception failure)
        {
            firstFailure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure);
        }
        try { ReleaseCompiledSceneRetainedResources(); }
        catch (Exception failure)
        {
            firstFailure ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure);
        }
        firstFailure?.Throw();
    }

    private void DisposeMaskBindGroupResource(
        MaskBindGroupResource resource)
    {
        QueueBindGroupRelease(resource.BindGroupPtr);
        resource.SamplingBuffer.Dispose();
    }

    private void ConfigureMaskTextureBounds(GpuTexture texture, MaskPixelBounds bounds)
    {
        _maskTextureBounds[texture] = bounds;
        if (_maskBindGroups.TryGetValue(texture, out var resource))
        {
            var samplingUniforms = CreateMaskSamplingUniforms(bounds);
            if (!resource.SamplingUniforms.Equals(samplingUniforms))
            {
                resource.SamplingBuffer.WriteSingle(samplingUniforms);
                resource.SamplingUniforms = samplingUniforms;
            }
        }
    }

    private MaskSamplingUniforms GetMaskSamplingUniforms(GpuTexture texture)
    {
        if (_maskTextureBounds.TryGetValue(texture, out var bounds))
        {
            return CreateMaskSamplingUniforms(bounds);
        }

        return CreateMaskSamplingUniforms(new MaskPixelBounds(0, 0, texture.Width, texture.Height));
    }

    private static MaskSamplingUniforms CreateMaskSamplingUniforms(MaskPixelBounds bounds)
    {
        return new MaskSamplingUniforms
        {
            Coordinate0 = new Vector4(bounds.X, bounds.Y, 0f, 0f),
            Coordinate1 = new Vector4(
                1f / bounds.Width,
                1f / bounds.Height,
                0f,
                0f),
            Options = new Vector4(1f, 0f, 0f, 0f)
        };
    }

    private bool CanReuseMaskTexture(GpuTexture texture)
    {
        var textureContext = texture.Context;
        return !texture.IsDisposed
            && textureContext != null
            && ReferenceEquals(textureContext, _context)
            && texture.TexturePtr != null
            && texture.ViewPtr != null;
    }

    private static bool BlendModeRequiresPremultipliedSource(GpuBlendMode blendMode)
    {
        return blendMode is
            GpuBlendMode.SrcIn or
            GpuBlendMode.SrcOut or
            GpuBlendMode.SrcAtop or
            GpuBlendMode.DstAtop or
            GpuBlendMode.Xor or
            GpuBlendMode.DstOver or
            GpuBlendMode.Modulate or
            GpuBlendMode.Multiply or
            GpuBlendMode.Screen or
            GpuBlendMode.Darken or
            GpuBlendMode.Lighten or
            GpuBlendMode.Exclusion;
    }

    private static string GetFragmentEntryPoint(
        DrawCallType type,
        GpuBlendMode blendMode,
        GpuTextureAlphaMode textureAlphaMode,
        bool writesOpacityMask,
        bool hasMask)
    {
        string entryPoint;
        if (writesOpacityMask)
        {
            entryPoint = "fs_mask";
        }
        else if (!BlendModeRequiresPremultipliedSource(blendMode))
        {
            entryPoint = "fs_main";
        }
        else
        {
            entryPoint = (type is DrawCallType.Texture or DrawCallType.HintedGlyphPaint) && textureAlphaMode == GpuTextureAlphaMode.Premultiplied
                ? "fs_main"
                : "fs_main_premultiplied";
        }

        return !hasMask
            ? $"{entryPoint}_unmasked"
            : entryPoint;
    }

    private static GpuTextureAlphaMode GetPipelineSourceAlphaMode(
        DrawCallType type,
        GpuBlendMode blendMode,
        GpuTextureAlphaMode textureAlphaMode,
        bool writesOpacityMask = false)
    {
        if (writesOpacityMask || BlendModeRequiresPremultipliedSource(blendMode))
        {
            return GpuTextureAlphaMode.Premultiplied;
        }

        return type is DrawCallType.Texture or DrawCallType.HintedGlyphPaint
            ? textureAlphaMode
            : GpuTextureAlphaMode.Straight;
    }

    private static string GetSolidRectFragmentEntryPoint(
        GpuBlendMode blendMode,
        bool writesOpacityMask,
        bool hasMask)
    {
        string entryPoint = writesOpacityMask
            ? "fs_solid_rect_mask"
            : BlendModeRequiresPremultipliedSource(blendMode)
                ? "fs_solid_rect_premultiplied"
                : "fs_solid_rect_main";
        return hasMask ? entryPoint : $"{entryPoint}_unmasked";
    }

    private static string GetSolidRoundedFragmentEntryPoint(
        GpuBlendMode blendMode,
        bool writesOpacityMask,
        bool hasMask)
    {
        string entryPoint = writesOpacityMask
            ? "fs_solid_rounded_mask"
            : BlendModeRequiresPremultipliedSource(blendMode)
                ? "fs_solid_rounded_premultiplied"
                : "fs_solid_rounded_main";
        return hasMask ? entryPoint : $"{entryPoint}_unmasked";
    }

    private static byte GetVectorPipelineKind(in CompositorDrawCall drawCall) =>
        drawCall.IsSolidRounded ? (byte)2 : drawCall.IsSolidRect ? (byte)1 : (byte)0;

    private RenderPipeline* GetSolidRectPipeline(
        GpuBlendMode blendMode,
        bool isOffscreen,
        TextureFormat? overrideFormat = null,
        bool hasMask = true)
    {
        isOffscreen = RequiresSeparateOffscreenPipeline(isOffscreen, DrawCallType.Vector);
        if (!overrideFormat.HasValue &&
            blendMode == GpuBlendMode.SrcOver &&
            !hasMask)
        {
            var cachedPipeline = isOffscreen
                ? _solidRectPipelineOffscreen
                : _solidRectPipeline;
            if (cachedPipeline != null)
            {
                return cachedPipeline;
            }
        }

        var selectionKey = new PipelineSelectionKey(
            DrawCallType.Vector,
            1,
            blendMode,
            isOffscreen,
            overrideFormat,
            GpuTextureAlphaMode.Straight,
            hasMask);
        if (_selectedPipelines.TryGetValue(selectionKey, out var selectedPipeline))
        {
            return (RenderPipeline*)selectedPipeline;
        }

        bool writesOpacityMask = overrideFormat == TextureFormat.R8Unorm;
        string fragmentEntryPoint = GetSolidRectFragmentEntryPoint(
            blendMode,
            writesOpacityMask,
            hasMask);
        bool useLeanSolidRectShader =
            string.Equals(fragmentEntryPoint, "fs_solid_rect_main_unmasked", StringComparison.Ordinal);
        var shaderModule = useLeanSolidRectShader
            ? _pipelineCache.GetOrCreateShader(
                "NativeVectorSolidRect",
                Shaders.NativeVectorSolidRectShader,
                "NativeVectorSolidRectShader")
            : _pipelineCache.GetOrCreateShader(
                "Vector",
                Shaders.VectorShader,
                "VectorShader");
        var pipelineLayout = isOffscreen
            ? _vectorPipelineLayoutOffscreen
            : _vectorPipelineLayout;

        Span<VertexAttribute> attributes = stackalloc VertexAttribute[8];
        attributes[0] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 0, ShaderLocation = 0 };
        attributes[1] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 8, ShaderLocation = 1 };
        attributes[2] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 24, ShaderLocation = 2 };
        attributes[3] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 32, ShaderLocation = 3 };
        attributes[4] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 36, ShaderLocation = 4 };
        attributes[5] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 44, ShaderLocation = 5 };
        attributes[6] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 48, ShaderLocation = 6 };
        attributes[7] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 52, ShaderLocation = 7 };

        fixed (VertexAttribute* attributesPointer = attributes)
        {
            Span<VertexBufferLayout> layouts = stackalloc VertexBufferLayout[1];
            layouts[0] = new VertexBufferLayout
            {
                ArrayStride = (uint)Unsafe.SizeOf<VectorVertex>(),
                StepMode = VertexStepMode.Vertex,
                AttributeCount = 8,
                Attributes = attributesPointer
            };

            string targetKey = overrideFormat.HasValue ? $"_{overrideFormat.Value}" : string.Empty;
            string pipelineKey = $"SolidRect_{(isOffscreen ? "Offscreen_" : string.Empty)}{blendMode}{targetKey}_{fragmentEntryPoint}";
            var pipeline = _pipelineCache.GetOrCreateRenderPipeline(
                pipelineKey,
                shaderModule,
                layouts,
                "vs_solid_rect",
                fragmentEntryPoint,
                overrideFormat ?? RenderFormat,
                PrimitiveTopology.TriangleList,
                enableBlend: true,
                enableDepthStencil: false,
                sampleCount: isOffscreen ? 1u : Options.PrimarySampleCount,
                blendMode: blendMode,
                pipelineLayout: pipelineLayout,
                sourceAlphaMode: GetPipelineSourceAlphaMode(
                    DrawCallType.Vector,
                    blendMode,
                    GpuTextureAlphaMode.Straight, writesOpacityMask));
            _selectedPipelines[selectionKey] = (nint)pipeline;
            return pipeline;
        }
    }

    private RenderPipeline* GetSolidRoundedPipeline(
        GpuBlendMode blendMode,
        bool isOffscreen,
        TextureFormat? overrideFormat = null,
        bool hasMask = true)
    {
        isOffscreen = RequiresSeparateOffscreenPipeline(isOffscreen, DrawCallType.Vector);
        if (!overrideFormat.HasValue &&
            blendMode == GpuBlendMode.SrcOver &&
            !hasMask)
        {
            var cachedPipeline = isOffscreen
                ? _solidRoundedPipelineOffscreen
                : _solidRoundedPipeline;
            if (cachedPipeline != null)
            {
                return cachedPipeline;
            }
        }

        var selectionKey = new PipelineSelectionKey(
            DrawCallType.Vector,
            2,
            blendMode,
            isOffscreen,
            overrideFormat,
            GpuTextureAlphaMode.Straight,
            hasMask);
        if (_selectedPipelines.TryGetValue(selectionKey, out var selectedPipeline))
        {
            return (RenderPipeline*)selectedPipeline;
        }

        var shaderModule = _pipelineCache.GetOrCreateShader(
            "Vector",
            Shaders.VectorShader,
            "VectorShader");
        var pipelineLayout = isOffscreen
            ? _vectorPipelineLayoutOffscreen
            : _vectorPipelineLayout;

        Span<VertexAttribute> attributes = stackalloc VertexAttribute[8];
        attributes[0] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 0, ShaderLocation = 0 };
        attributes[1] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 8, ShaderLocation = 1 };
        attributes[2] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 24, ShaderLocation = 2 };
        attributes[3] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 32, ShaderLocation = 3 };
        attributes[4] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 36, ShaderLocation = 4 };
        attributes[5] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 44, ShaderLocation = 5 };
        attributes[6] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 48, ShaderLocation = 6 };
        attributes[7] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 52, ShaderLocation = 7 };

        fixed (VertexAttribute* attributesPointer = attributes)
        {
            Span<VertexBufferLayout> layouts = stackalloc VertexBufferLayout[1];
            layouts[0] = new VertexBufferLayout
            {
                ArrayStride = (uint)Unsafe.SizeOf<VectorVertex>(),
                StepMode = VertexStepMode.Vertex,
                AttributeCount = 8,
                Attributes = attributesPointer
            };

            bool writesOpacityMask = overrideFormat == TextureFormat.R8Unorm;
            string fragmentEntryPoint = GetSolidRoundedFragmentEntryPoint(
                blendMode,
                writesOpacityMask,
                hasMask);
            string targetKey = overrideFormat.HasValue ? $"_{overrideFormat.Value}" : string.Empty;
            string pipelineKey = $"SolidRounded_{(isOffscreen ? "Offscreen_" : string.Empty)}{blendMode}{targetKey}_{fragmentEntryPoint}";
            var pipeline = _pipelineCache.GetOrCreateRenderPipeline(
                pipelineKey,
                shaderModule,
                layouts,
                "vs_solid_rounded",
                fragmentEntryPoint,
                overrideFormat ?? RenderFormat,
                PrimitiveTopology.TriangleList,
                enableBlend: true,
                enableDepthStencil: false,
                sampleCount: isOffscreen ? 1u : Options.PrimarySampleCount,
                blendMode: blendMode,
                pipelineLayout: pipelineLayout,
                sourceAlphaMode: GetPipelineSourceAlphaMode(
                    DrawCallType.Vector,
                    blendMode,
                    GpuTextureAlphaMode.Straight, writesOpacityMask));
            if (!overrideFormat.HasValue &&
                blendMode == GpuBlendMode.SrcOver &&
                !hasMask)
            {
                if (isOffscreen)
                {
                    _solidRoundedPipelineOffscreen = pipeline;
                }
                else
                {
                    _solidRoundedPipeline = pipeline;
                }
            }
            else
            {
                _selectedPipelines[selectionKey] = (nint)pipeline;
            }

            return pipeline;
        }
    }

    private RenderPipeline* GetVectorPipeline(
        in CompositorDrawCall drawCall,
        bool isOffscreen,
        TextureFormat? overrideFormat = null,
        bool hasMask = true)
    {
        return GetVectorPipelineKind(drawCall) switch
        {
            2 => GetSolidRoundedPipeline(
                drawCall.BlendMode,
                isOffscreen,
                overrideFormat,
                hasMask),
            1 => GetSolidRectPipeline(
                drawCall.BlendMode,
                isOffscreen,
                overrideFormat,
                hasMask),
            _ => GetPipeline(
                DrawCallType.Vector,
                drawCall.BlendMode,
                isOffscreen,
                overrideFormat: overrideFormat,
                hasMask: hasMask)
        };
    }

    // The primary/offscreen binding layouts are aliases. When both targets
    // use one sample, their descriptors differ only in the old logical name.
    // Keep format, blend, mask, texture alpha and shader entry in the key.
    private bool RequiresSeparateOffscreenPipeline(bool isOffscreen, DrawCallType type)
    {
        if (!isOffscreen || Options.PrimarySampleCount != 1) return isOffscreen;
        return type switch
        {
            DrawCallType.Vector => _vectorPipelineLayoutOffscreen != _vectorPipelineLayout,
            DrawCallType.Text => _textPipelineLayoutOffscreen != _textPipelineLayout,
            DrawCallType.Texture => _texturePipelineLayoutOffscreen != _texturePipelineLayout,
            DrawCallType.HintedGlyphPaint => false,
            _ => true
        };
    }

    private RenderPipeline* GetPipeline(
        DrawCallType type,
        GpuBlendMode blendMode,
        bool isOffscreen,
        TextureFormat? overrideFormat = null,
        GpuTextureAlphaMode textureAlphaMode = GpuTextureAlphaMode.Premultiplied,
        bool hasMask = true)
    {
        isOffscreen = RequiresSeparateOffscreenPipeline(isOffscreen, type);
        var key = new PipelineSelectionKey(
            type,
            0,
            blendMode,
            isOffscreen,
            overrideFormat,
            textureAlphaMode,
            hasMask);
        if (_selectedPipelines.TryGetValue(key, out var selectedPipeline))
        {
            return (RenderPipeline*)selectedPipeline;
        }

        var pipeline = CreatePipeline(
            type,
            blendMode,
            isOffscreen,
            overrideFormat,
            textureAlphaMode,
            hasMask);
        _selectedPipelines[key] = (nint)pipeline;
        return pipeline;
    }

    private RenderPipeline* CreatePipeline(
        DrawCallType type,
        GpuBlendMode blendMode,
        bool isOffscreen,
        TextureFormat? overrideFormat,
        GpuTextureAlphaMode textureAlphaMode,
        bool hasMask)
    {
        uint sampleCount = isOffscreen ? 1u : Options.PrimarySampleCount;

        if (type == DrawCallType.HintedGlyphPaint)
            return CreateHintedGlyphPaintPipeline(blendMode, isOffscreen, overrideFormat, textureAlphaMode, hasMask);

        if (!overrideFormat.HasValue && blendMode == GpuBlendMode.SrcOver)
        {
            if (type == DrawCallType.Text && !hasMask)
            {
                var cachedPipeline = isOffscreen
                    ? _textPipelineOffscreen
                    : _textPipeline;
                if (cachedPipeline != null)
                {
                    return cachedPipeline;
                }
            }

            if (type == DrawCallType.Vector && !hasMask)
            {
                var cachedPipeline = isOffscreen
                    ? _vectorPipelineOffscreen
                    : _vectorPipeline;
                if (cachedPipeline != null)
                {
                    return cachedPipeline;
                }
            }

            if (type == DrawCallType.Texture &&
                !hasMask)
            {
                var cachedPipeline = isOffscreen
                    ? _texturePipelineOffscreen
                    : _texturePipeline;
                if (cachedPipeline != null)
                {
                    return cachedPipeline;
                }
            }
        }

        if (type == DrawCallType.Text)
        {
            string textBaseName = isOffscreen ? "Text_Offscreen" : "Text";
            var textShaderModule = _pipelineCache.GetOrCreateShader("Text", Shaders.TextShader, "TextShader");
            var textPipelineLayout = isOffscreen ? _textPipelineLayoutOffscreen : _textPipelineLayout;

            Span<VertexAttribute> textAttrs = stackalloc VertexAttribute[8];
            textAttrs[0] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 0, ShaderLocation = 0 }; // SnappedLogicalPos
            textAttrs[1] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 8, ShaderLocation = 1 }; // BasisX
            textAttrs[2] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 16, ShaderLocation = 2 }; // BasisY
            textAttrs[3] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 24, ShaderLocation = 3 }; // BearSize
            textAttrs[4] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 40, ShaderLocation = 4 }; // TexCoords
            textAttrs[5] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 56, ShaderLocation = 5 }; // Color
            textAttrs[6] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 72, ShaderLocation = 6 }; // ScaleBoldItalicUseMvp
            textAttrs[7] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 88, ShaderLocation = 7 }; // BrushIndex

            fixed (VertexAttribute* textAttribsPtr = textAttrs)
            {
                Span<VertexBufferLayout> textVertexLayouts = stackalloc VertexBufferLayout[1];
                textVertexLayouts[0] = new VertexBufferLayout
                {
                    ArrayStride = (uint)Unsafe.SizeOf<GlyphInstance>(),
                    StepMode = VertexStepMode.Instance,
                    AttributeCount = 8,
                    Attributes = textAttribsPtr
                };

                bool writesOpacityMask = overrideFormat == TextureFormat.R8Unorm;
                var textFragmentEntryPoint = GetFragmentEntryPoint(
                    type,
                    blendMode,
                    GpuTextureAlphaMode.Straight,
                    writesOpacityMask,
                    hasMask);
                var textSourceAlphaMode = GetPipelineSourceAlphaMode(type, blendMode, GpuTextureAlphaMode.Straight,
                    overrideFormat == TextureFormat.R8Unorm);
                string textFragmentKey = textFragmentEntryPoint == "fs_main" ? string.Empty : $"_{textFragmentEntryPoint}";
                string textPipelineKey = overrideFormat.HasValue
                    ? $"{textBaseName}_{blendMode}_{overrideFormat.Value}{textFragmentKey}"
                    : $"{textBaseName}_{blendMode}{textFragmentKey}";

                return _pipelineCache.GetOrCreateRenderPipeline(
                    textPipelineKey,
                    textShaderModule,
                    textVertexLayouts,
                    "vs_main",
                    textFragmentEntryPoint,
                    overrideFormat ?? RenderFormat,
                    PrimitiveTopology.TriangleList,
                    enableBlend: true,
                    enableDepthStencil: false,
                    sampleCount: sampleCount,
                    blendMode: blendMode,
                    pipelineLayout: textPipelineLayout,
                    sourceAlphaMode: textSourceAlphaMode
                );
            }
        }

        string baseName;
        ShaderModule* shaderModule;
        PipelineLayout* pipelineLayout;
        bool writesMaskTarget = overrideFormat == TextureFormat.R8Unorm;
        bool useRetainedUnmaskedTexture =
            type == DrawCallType.Texture && !hasMask && !writesMaskTarget;
        if (type == DrawCallType.Vector)
        {
            baseName = isOffscreen ? "Vector_Offscreen" : "Vector";
            shaderModule = _pipelineCache.GetOrCreateShader("Vector", Shaders.VectorShader, "VectorShader");
            pipelineLayout = isOffscreen ? _vectorPipelineLayoutOffscreen : _vectorPipelineLayout;
        }
        else if (type == DrawCallType.Texture)
        {
            baseName = isOffscreen ? "Texture_Offscreen" : "Texture";
            shaderModule = useRetainedUnmaskedTexture
                ? _pipelineCache.GetOrCreateShader(
                    "NativeTextureRetainedUnmasked",
                    Shaders.NativeTextureRetainedUnmaskedShader,
                    "NativeTextureRetainedUnmaskedShader")
                : _pipelineCache.GetOrCreateShader("Texture", Shaders.TextureShader, "TextureShader");
            pipelineLayout = isOffscreen ? _texturePipelineLayoutOffscreen : _texturePipelineLayout;
        }
        else
        {
            throw new ArgumentException($"Unsupported pipeline draw call type: {type}");
        }

        Span<VertexAttribute> vectorAttrs = stackalloc VertexAttribute[8];
        vectorAttrs[0] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 0, ShaderLocation = 0 }; // Position
        vectorAttrs[1] = new VertexAttribute { Format = VertexFormat.Float32x4, Offset = 8, ShaderLocation = 1 }; // Color
        vectorAttrs[2] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 24, ShaderLocation = 2 }; // TexCoord
        vectorAttrs[3] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 32, ShaderLocation = 3 }; // BrushIndex
        vectorAttrs[4] = new VertexAttribute { Format = VertexFormat.Float32x2, Offset = 36, ShaderLocation = 4 }; // ShapeSize
        vectorAttrs[5] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 44, ShaderLocation = 5 }; // CornerRadius
        vectorAttrs[6] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 48, ShaderLocation = 6 }; // StrokeThickness
        vectorAttrs[7] = new VertexAttribute { Format = VertexFormat.Float32, Offset = 52, ShaderLocation = 7 }; // ShapeType

        fixed (VertexAttribute* attribsPtr = vectorAttrs)
        {
            Span<VertexBufferLayout> vertexLayouts = stackalloc VertexBufferLayout[1];
            vertexLayouts[0] = new VertexBufferLayout
            {
                ArrayStride = (uint)Unsafe.SizeOf<VectorVertex>(),
                StepMode = VertexStepMode.Vertex,
                AttributeCount = 8,
                Attributes = attribsPtr
            };

            var fragmentEntryPoint = useRetainedUnmaskedTexture
                ? "fs_retained_image_unmasked"
                : GetFragmentEntryPoint(
                    type,
                    blendMode,
                    textureAlphaMode,
                    writesMaskTarget,
                    hasMask);
            var sourceAlphaMode = useRetainedUnmaskedTexture
                ? GpuTextureAlphaMode.Premultiplied
                : GetPipelineSourceAlphaMode(type, blendMode, textureAlphaMode, writesMaskTarget);
            string alphaModeKey = type == DrawCallType.Texture
                ? (useRetainedUnmaskedTexture ? "_RetainedUnmasked" : $"_{textureAlphaMode}")
                : string.Empty;
            string fragmentKey = fragmentEntryPoint == "fs_main" ? string.Empty : $"_{fragmentEntryPoint}";
            string pipelineKey = overrideFormat.HasValue
                ? $"{baseName}_{blendMode}_{overrideFormat.Value}{alphaModeKey}{fragmentKey}"
                : $"{baseName}_{blendMode}{alphaModeKey}{fragmentKey}";

            return _pipelineCache.GetOrCreateRenderPipeline(
                pipelineKey,
                shaderModule,
                vertexLayouts,
                "vs_main",
                fragmentEntryPoint,
                overrideFormat ?? RenderFormat,
                PrimitiveTopology.TriangleList,
                enableBlend: true,
                enableDepthStencil: false,
                sampleCount: sampleCount,
                blendMode: blendMode,
                pipelineLayout: pipelineLayout,
                sourceAlphaMode: sourceAlphaMode
            );
        }
    }

    private RenderPipeline* GetRetainedGlyphPipeline(GpuBlendMode blendMode, bool isOffscreen)
    {
        if (_retainedGlyphShaderModule == null)
        {
            _retainedGlyphShaderModule = _pipelineCache.GetOrCreateShader(
                "RetainedGlyph",
                RetainedGlyphShaders.Source,
                "RetainedGlyphShader");
        }

        return _pipelineCache.GetOrCreateRenderPipeline(
            $"RetainedGlyph_{(isOffscreen ? "Offscreen" : "Primary")}_{blendMode}",
            _retainedGlyphShaderModule,
            ReadOnlySpan<VertexBufferLayout>.Empty,
            targetFormat: RenderFormat,
            enableBlend: true,
            sampleCount: isOffscreen ? 1u : Options.PrimarySampleCount,
            blendMode: blendMode,
            pipelineLayout: isOffscreen
                ? _retainedGlyphPipelineLayoutOffscreen
                : _retainedGlyphPipelineLayout,
            sourceAlphaMode: GpuTextureAlphaMode.Premultiplied);
    }

    private void PushGeometryClipValue(PathGeometry geometry, Matrix4x4 transform)
    {
        if (PrimitivePathGeometry.TryGetAxisAlignedRectangleBounds(
                geometry,
                out Vector2 min,
                out Vector2 max))
        {
            PushClipRect(
                new Rect(min, max - min),
                transform);
            return;
        }

        RecordGeometryMaskKind(geometry, transform);
        if (TryPushAnalyticCanonicalGeometryMask(geometry, transform))
        {
            _clipScopeIsGeometryMask.Push(true);
            return;
        }

        PushGeometryMask(geometry, transform);
        _clipScopeIsGeometryMask.Push(true);
    }

    private void RecordGeometryMaskKind(
        PathGeometry geometry,
        Matrix4x4 transform)
    {
        if (!geometry.IsCombined &&
            geometry.Figures.Count == 1 &&
            RoundedRectanglePathGeometry.TryReadCanonicalContour(
                geometry.Figures[0],
                out RoundedRectanglePathContour contour))
        {
            if (HasRoundedCorners(contour))
            {
                _currentFrameRoundedGeometryMaskDemand++;
                _peakRoundedGeometryMaskDemand = Math.Max(
                    _peakRoundedGeometryMaskDemand,
                    _currentFrameRoundedGeometryMaskDemand);
            }
            else
            {
                _currentFrameAffineRectangleMaskDemand++;
                _peakAffineRectangleMaskDemand = Math.Max(
                    _peakAffineRectangleMaskDemand,
                    _currentFrameAffineRectangleMaskDemand);
            }
            float offAxis = MathF.Max(
                MathF.Abs(transform.M12),
                MathF.Abs(transform.M21));
            _minimumCanonicalGeometryMaskOffAxis = MathF.Min(
                _minimumCanonicalGeometryMaskOffAxis,
                offAxis);
            _maximumCanonicalGeometryMaskOffAxis = MathF.Max(
                _maximumCanonicalGeometryMaskOffAxis,
                offAxis);
            if (!IsAxisAlignedClipTransform(transform))
            {
                _currentFrameNonAxisAlignedCanonicalGeometryMaskDemand++;
                _peakNonAxisAlignedCanonicalGeometryMaskDemand = Math.Max(
                    _peakNonAxisAlignedCanonicalGeometryMaskDemand,
                    _currentFrameNonAxisAlignedCanonicalGeometryMaskDemand);
            }
        }
        else
        {
            _currentFrameGeneralGeometryMaskDemand++;
            _peakGeneralGeometryMaskDemand = Math.Max(
                _peakGeneralGeometryMaskDemand,
                _currentFrameGeneralGeometryMaskDemand);
        }
    }

    private void ResetMaskClassificationFrameMetrics()
    {
        _currentFrameAffineRectangleMaskDemand = 0;
        _currentFrameRoundedGeometryMaskDemand = 0;
        _currentFrameNonAxisAlignedCanonicalGeometryMaskDemand = 0;
        _currentFrameGeneralGeometryMaskDemand = 0;
        _currentFrameOpacityMaskDemand = 0;
        _incrementalPagesBlockedByAnalyticMask = false;
    }

    private static bool HasRoundedCorners(
        RoundedRectanglePathContour contour) =>
        contour.CornerRadiiX != Vector4.Zero &&
        contour.CornerRadiiY != Vector4.Zero;

    private bool TryPushAnalyticCanonicalGeometryMask(
        PathGeometry geometry,
        Matrix4x4 transform)
    {
        // The outermost RenderOffscreen transaction is also the direct
        // presentation path for imported Dawn drawables. Its fragment
        // coordinates and mask layout are equivalent to the primary target,
        // so canonical clips remain analytic there. Nested layer/effect
        // transactions retain the texture fallback until their composed
        // parent-mask lifetime is represented explicitly.
        if (_offscreenRenderDepth > 1 || geometry.IsCombined)
        {
            return false;
        }

        RoundedRectanglePathContour contour;
        float ringInset = 0f;
        bool isRoundedRing = TryReadUniformRoundedRing(
            geometry,
            out contour,
            out ringInset);
        bool isRectangularHoleRing = TryReadRectangularHoleRing(
            geometry,
            out RoundedRectanglePathContour rectangularHoleOuter,
            out RoundedRectanglePathContour rectangularHoleInner);
        if (!isRoundedRing &&
            !isRectangularHoleRing &&
            (geometry.Figures.Count != 1 ||
             !RoundedRectanglePathGeometry.TryReadCanonicalContour(
                 geometry.Figures[0],
                 out contour)))
        {
            return false;
        }
        if (!isRoundedRing && isRectangularHoleRing)
        {
            contour = rectangularHoleOuter;
        }
        if (!isRoundedRing &&
            !isRectangularHoleRing &&
            _maskStack.Count != 0)
        {
            return false;
        }

        Matrix4x4 normalizedTransform =
            transform == default
                ? Matrix4x4.Identity
                : transform;
        var localToLogical = new Matrix3x2(
            normalizedTransform.M11,
            normalizedTransform.M12,
            normalizedTransform.M21,
            normalizedTransform.M22,
            normalizedTransform.M41,
            normalizedTransform.M42);
        float dpiScale =
            _currentDpiScale > 0f
                ? _currentDpiScale
                : 1f;
        var logicalToPhysical = new Matrix3x2(
            dpiScale,
            0f,
            0f,
            dpiScale,
            CurrentCanvasPixelX,
            CurrentCanvasPixelY);
        Matrix3x2 localToPhysical =
            localToLogical * logicalToPhysical;
        if (!Matrix3x2.Invert(
                localToPhysical,
                out Matrix3x2 physicalToLocal) ||
            !IsFinite(physicalToLocal))
        {
            return false;
        }

        var samplingUniforms = new MaskSamplingUniforms
        {
            Coordinate0 = new Vector4(
                physicalToLocal.M11,
                physicalToLocal.M21,
                physicalToLocal.M31,
                isRectangularHoleRing
                    ? rectangularHoleInner.Left
                    : 0f),
            Coordinate1 = new Vector4(
                physicalToLocal.M12,
                physicalToLocal.M22,
                physicalToLocal.M32,
                isRectangularHoleRing
                    ? rectangularHoleInner.Top
                    : 0f),
            Bounds = new Vector4(
                contour.Left,
                contour.Top,
                contour.Right,
                contour.Bottom),
            CornerRadiiX = contour.CornerRadiiX,
            CornerRadiiY = contour.CornerRadiiY,
            Options = new Vector4(
                isRectangularHoleRing
                    ? 4f
                    : isRoundedRing
                        ? 3f
                        : 2f,
                1f,
                isRectangularHoleRing
                    ? rectangularHoleInner.Right
                    : ringInset,
                isRectangularHoleRing
                    ? rectangularHoleInner.Bottom
                    : 0f)
        };
        if (_maskStack.Count != 0)
        {
            if (_maskStack.Count == 1 &&
                isRectangularHoleRing &&
                TryComposeAnalyticOuterWithRectangularHole(
                    _maskStack.Peek(),
                    samplingUniforms,
                    rectangularHoleOuter,
                    rectangularHoleInner,
                    out MaskSamplingUniforms composedSamplingUniforms))
            {
                samplingUniforms = composedSamplingUniforms;
            }
            else if (_maskStack.Count != 1 ||
                     !MatchesAnalyticOuter(_maskStack.Peek(), samplingUniforms))
            {
                return false;
            }
        }

        CommitPendingDrawCalls();
        MaskBindGroupResource resource =
            RentAnalyticMaskResource(samplingUniforms);
        var logicalBounds = new Rect(
            contour.Left,
            contour.Top,
            contour.Width,
            contour.Height);
        MaskPixelBounds bounds =
            GetBoundedMaskPixelBounds(
                logicalBounds,
                normalizedTransform);
        _maskStack.Push(
            new MaskTextureState(
                null,
                bounds,
                resource));
        return true;
    }

    private static bool MatchesAnalyticOuter(
        MaskTextureState parent,
        MaskSamplingUniforms ring)
    {
        if (parent.AnalyticResource is not { } resource)
        {
            return false;
        }

        MaskSamplingUniforms outer = resource.SamplingUniforms;
        return outer.Options.X == 2f &&
            outer.Coordinate0 == ring.Coordinate0 &&
            outer.Coordinate1 == ring.Coordinate1 &&
            outer.Bounds == ring.Bounds &&
            outer.CornerRadiiX == ring.CornerRadiiX &&
            outer.CornerRadiiY == ring.CornerRadiiY;
    }

    private static bool TryComposeAnalyticOuterWithRectangularHole(
        MaskTextureState parent,
        MaskSamplingUniforms ring,
        RoundedRectanglePathContour ringOuter,
        RoundedRectanglePathContour ringInner,
        out MaskSamplingUniforms composed)
    {
        composed = default;
        if (parent.AnalyticResource is not { } resource)
        {
            return false;
        }

        MaskSamplingUniforms outer = resource.SamplingUniforms;
        if (outer.Options.X != 2f ||
            new Vector3(outer.Coordinate0.X, outer.Coordinate0.Y, outer.Coordinate0.Z) !=
                new Vector3(ring.Coordinate0.X, ring.Coordinate0.Y, ring.Coordinate0.Z) ||
            new Vector3(outer.Coordinate1.X, outer.Coordinate1.Y, outer.Coordinate1.Z) !=
                new Vector3(ring.Coordinate1.X, ring.Coordinate1.Y, ring.Coordinate1.Z) ||
            outer.Bounds != new Vector4(
                ringOuter.Left,
                ringOuter.Top,
                ringOuter.Right,
                ringOuter.Bottom))
        {
            return false;
        }

        composed = outer;
        composed.Coordinate0.W = ringInner.Left;
        composed.Coordinate1.W = ringInner.Top;
        composed.Options = new Vector4(
            4f,
            outer.Options.Y,
            ringInner.Right,
            ringInner.Bottom);
        return true;
    }

    private static bool TryReadUniformRoundedRing(
        PathGeometry geometry,
        out RoundedRectanglePathContour outer,
        out float inset)
    {
        outer = default;
        inset = 0f;
        if (geometry.FillRule != FillRule.EvenOdd ||
            geometry.Figures.Count != 2 ||
            !RoundedRectanglePathGeometry.TryReadCanonicalContour(
                geometry.Figures[0],
                out outer) ||
            !RoundedRectanglePathGeometry.TryReadCanonicalContour(
                geometry.Figures[1],
                out RoundedRectanglePathContour inner))
        {
            return false;
        }

        float left = inner.Left - outer.Left;
        float top = inner.Top - outer.Top;
        float right = outer.Right - inner.Right;
        float bottom = outer.Bottom - inner.Bottom;
        float tolerance = MathF.Max(outer.Width, outer.Height) * 0.0001f + 0.0001f;
        if (left <= tolerance ||
            MathF.Abs(top - left) > tolerance ||
            MathF.Abs(right - left) > tolerance ||
            MathF.Abs(bottom - left) > tolerance ||
            !InsetRadiiMatch(inner.CornerRadiiX, outer.CornerRadiiX, left, tolerance) ||
            !InsetRadiiMatch(inner.CornerRadiiY, outer.CornerRadiiY, left, tolerance))
        {
            return false;
        }

        inset = left;
        return true;
    }

    private static bool TryReadRectangularHoleRing(
        PathGeometry geometry,
        out RoundedRectanglePathContour outer,
        out RoundedRectanglePathContour inner)
    {
        outer = default;
        inner = default;
        if (geometry.FillRule != FillRule.EvenOdd ||
            geometry.Figures.Count != 2 ||
            !RoundedRectanglePathGeometry.TryReadCanonicalContour(
                geometry.Figures[0],
                out outer) ||
            !RoundedRectanglePathGeometry.TryReadCanonicalContour(
                geometry.Figures[1],
                out inner) ||
            HasRoundedCorners(inner))
        {
            return false;
        }

        return inner.Left >= outer.Left &&
            inner.Top >= outer.Top &&
            inner.Right <= outer.Right &&
            inner.Bottom <= outer.Bottom &&
            inner.Left < inner.Right &&
            inner.Top < inner.Bottom;
    }

    private static bool InsetRadiiMatch(
        Vector4 inner,
        Vector4 outer,
        float inset,
        float tolerance) =>
        MathF.Abs(inner.X - MathF.Max(0f, outer.X - inset)) <= tolerance &&
        MathF.Abs(inner.Y - MathF.Max(0f, outer.Y - inset)) <= tolerance &&
        MathF.Abs(inner.Z - MathF.Max(0f, outer.Z - inset)) <= tolerance &&
        MathF.Abs(inner.W - MathF.Max(0f, outer.W - inset)) <= tolerance;

    private static bool IsFinite(Matrix3x2 matrix) =>
        float.IsFinite(matrix.M11) &&
        float.IsFinite(matrix.M12) &&
        float.IsFinite(matrix.M21) &&
        float.IsFinite(matrix.M22) &&
        float.IsFinite(matrix.M31) &&
        float.IsFinite(matrix.M32);

    private nint GetActiveMaskBindGroupOverride()
    {
        if (_maskStack.Count == 0)
        {
            return 0;
        }

        return _maskStack.Peek().AnalyticResource?.BindGroupPtr ?? 0;
    }

    private void PushGeometryMask(PathGeometry geometry, Matrix4x4 transform)
    {
        CommitPendingDrawCalls();
        int preDrawCallCount = _drawCalls.Count;
        var savedState = ResetStateForMaskCompilation();

        try
        {
            var cmd = new RenderCommand
            {
                Type = RenderCommandType.DrawPath,
                Path = geometry,
                Brush = GeometryMaskCoverageBrush
            };
            CompilePathCommand(cmd, transform);
            CommitPendingDrawCalls();
        }
        finally
        {
            RestoreStateAfterMaskCompilation(savedState);
        }

        int maskDrawCallCount = _drawCalls.Count - preDrawCallCount;
        var maskDrawCalls = RentMaskDrawCallList(maskDrawCallCount);
        for (int i = preDrawCallCount; i < _drawCalls.Count; i++)
        {
            maskDrawCalls.Add(_drawCalls[i]);
        }
        _drawCalls.RemoveRange(preDrawCallCount, maskDrawCallCount);

        var maskBounds = geometry.TryGetBounds(out var min, out var max)
            ? GetBoundedMaskPixelBounds(new Rect(min, max - min), transform)
            : GetFullMaskPixelBounds();
        maskBounds = QuantizeMaskStorageBounds(IntersectWithActiveMask(maskBounds));
        var maskTex = RentMaskTexture(maskBounds);
        MaskTextureState? previousState =
            _maskStack.Count > 0
                ? _maskStack.Peek()
                : null;

        _maskRenderPasses.Add(new MaskRenderPassInfo
        {
            MaskTexture = maskTex,
            PreviousMaskTexture = previousState?.Texture,
            PreviousMaskBindGroupOverride =
                previousState?.AnalyticResource?.BindGroupPtr ?? 0,
            Bounds = maskBounds,
            TargetWidth = CurrentMaskTargetPixelWidthUInt,
            TargetHeight = CurrentMaskTargetPixelHeightUInt,
            DrawCalls = maskDrawCalls
        });

        _maskStack.Push(
            new MaskTextureState(maskTex, maskBounds, null));
    }

    private void PushOpacityMaskValue(Brush brush, Rect bounds, Matrix4x4 transform)
    {
        _currentFrameOpacityMaskDemand++;
        _peakOpacityMaskDemand = Math.Max(
            _peakOpacityMaskDemand,
            _currentFrameOpacityMaskDemand);
        if (TryPushAnalyticSolidOpacityMask(brush, bounds, transform))
        {
            return;
        }

        CommitPendingDrawCalls();
        int preDrawCallCount = _drawCalls.Count;
        var savedState = ResetStateForMaskCompilation();

        try
        {
            var cmd = new RenderCommand
            {
                Type = RenderCommandType.DrawRect,
                Rect = bounds,
                Brush = brush
            };
            CompileRectCommand(cmd, transform);
            CommitPendingDrawCalls();
        }
        finally
        {
            RestoreStateAfterMaskCompilation(savedState);
        }

        int maskDrawCallCount = _drawCalls.Count - preDrawCallCount;
        var maskDrawCalls = RentMaskDrawCallList(maskDrawCallCount);
        for (int i = preDrawCallCount; i < _drawCalls.Count; i++)
        {
            maskDrawCalls.Add(_drawCalls[i]);
        }
        _drawCalls.RemoveRange(preDrawCallCount, maskDrawCallCount);

        var maskBounds = QuantizeMaskStorageBounds(
            IntersectWithActiveMask(GetBoundedMaskPixelBounds(bounds, transform)));
        var maskTex = RentMaskTexture(maskBounds);
        MaskTextureState? previousState =
            _maskStack.Count > 0
                ? _maskStack.Peek()
                : null;

        _maskRenderPasses.Add(new MaskRenderPassInfo
        {
            MaskTexture = maskTex,
            PreviousMaskTexture = previousState?.Texture,
            PreviousMaskBindGroupOverride =
                previousState?.AnalyticResource?.BindGroupPtr ?? 0,
            Bounds = maskBounds,
            TargetWidth = CurrentMaskTargetPixelWidthUInt,
            TargetHeight = CurrentMaskTargetPixelHeightUInt,
            DrawCalls = maskDrawCalls
        });

        _maskStack.Push(
            new MaskTextureState(maskTex, maskBounds, null));
    }

    private bool TryPushAnalyticSolidOpacityMask(
        Brush brush,
        Rect bounds,
        Matrix4x4 transform)
    {
        if (brush is not SolidColorBrush solid ||
            _offscreenRenderDepth > 1 ||
            _maskStack.Count != 0)
        {
            return false;
        }

        Matrix4x4 normalizedTransform =
            transform == default
                ? Matrix4x4.Identity
                : transform;
        var localToLogical = new Matrix3x2(
            normalizedTransform.M11,
            normalizedTransform.M12,
            normalizedTransform.M21,
            normalizedTransform.M22,
            normalizedTransform.M41,
            normalizedTransform.M42);
        float dpiScale =
            _currentDpiScale > 0f
                ? _currentDpiScale
                : 1f;
        var logicalToPhysical = new Matrix3x2(
            dpiScale,
            0f,
            0f,
            dpiScale,
            CurrentCanvasPixelX,
            CurrentCanvasPixelY);
        Matrix3x2 localToPhysical =
            localToLogical * logicalToPhysical;
        if (!Matrix3x2.Invert(
                localToPhysical,
                out Matrix3x2 physicalToLocal) ||
            !IsFinite(physicalToLocal))
        {
            return false;
        }

        float sourceAlpha = solid.Color.W * solid.Opacity;
        float alpha = float.IsFinite(sourceAlpha)
            ? Math.Clamp(sourceAlpha, 0f, 1f)
            : 0f;
        var samplingUniforms = new MaskSamplingUniforms
        {
            Coordinate0 = new Vector4(
                physicalToLocal.M11,
                physicalToLocal.M21,
                physicalToLocal.M31,
                0f),
            Coordinate1 = new Vector4(
                physicalToLocal.M12,
                physicalToLocal.M22,
                physicalToLocal.M32,
                0f),
            Bounds = new Vector4(
                bounds.X,
                bounds.Y,
                bounds.Right,
                bounds.Bottom),
            Options = new Vector4(2f, alpha, 0f, 0f)
        };
        CommitPendingDrawCalls();
        MaskBindGroupResource resource =
            RentAnalyticMaskResource(samplingUniforms);
        _incrementalPagesBlockedByAnalyticMask = true;
        MaskPixelBounds pixelBounds =
            GetBoundedMaskPixelBounds(bounds, normalizedTransform);
        _maskStack.Push(
            new MaskTextureState(
                null,
                pixelBounds,
                resource));
        return true;
    }

    private void PushOpacityMaskValue(GpuPicture picture, Rect bounds, Matrix4x4 transform)
    {
        _currentFrameOpacityMaskDemand++;
        _peakOpacityMaskDemand = Math.Max(
            _peakOpacityMaskDemand,
            _currentFrameOpacityMaskDemand);
        CommitPendingDrawCalls();
        int preDrawCallCount = _drawCalls.Count;
        var savedState = ResetStateForMaskCompilation();

        try
        {
            PushClipRect(bounds, transform);
            try
            {
                CompilePicture(picture, transform);
            }
            finally
            {
                PopClipRect();
            }
            CommitPendingDrawCalls();
        }
        finally
        {
            RestoreStateAfterMaskCompilation(savedState);
        }

        int maskDrawCallCount = _drawCalls.Count - preDrawCallCount;
        var maskDrawCalls = RentMaskDrawCallList(maskDrawCallCount);
        for (int i = preDrawCallCount; i < _drawCalls.Count; i++)
        {
            maskDrawCalls.Add(_drawCalls[i]);
        }
        _drawCalls.RemoveRange(preDrawCallCount, maskDrawCallCount);

        var maskBounds = QuantizeMaskStorageBounds(
            IntersectWithActiveMask(GetBoundedMaskPixelBounds(bounds, transform)));
        var maskTex = RentMaskTexture(maskBounds);
        MaskTextureState? previousState =
            _maskStack.Count > 0
                ? _maskStack.Peek()
                : null;

        _maskRenderPasses.Add(new MaskRenderPassInfo
        {
            MaskTexture = maskTex,
            PreviousMaskTexture = previousState?.Texture,
            PreviousMaskBindGroupOverride =
                previousState?.AnalyticResource?.BindGroupPtr ?? 0,
            Bounds = maskBounds,
            TargetWidth = CurrentMaskTargetPixelWidthUInt,
            TargetHeight = CurrentMaskTargetPixelHeightUInt,
            DrawCalls = maskDrawCalls
        });

        _maskStack.Push(
            new MaskTextureState(maskTex, maskBounds, null));
    }

    private void PushOpacityMaskValue(
        PathGeometry path,
        Pen pen,
        Rect bounds,
        Matrix4x4 transform,
        bool isPenThicknessLocal,
        Matrix4x4 recordedTransform,
        RenderCommandGeometryCache? geometryCache,
        bool isEdgeAliased)
    {
        _currentFrameOpacityMaskDemand++;
        _peakOpacityMaskDemand = Math.Max(
            _peakOpacityMaskDemand,
            _currentFrameOpacityMaskDemand);
        CommitPendingDrawCalls();
        int preDrawCallCount = _drawCalls.Count;
        var savedState = ResetStateForMaskCompilation();

        try
        {
            var sourceCommand = new RenderCommand
            {
                Pen = pen,
                Transform = recordedTransform,
                IsPenThicknessLocal = isPenThicknessLocal,
                GeometryCache = geometryCache
            };
            var stroke = ResolveStrokeCompileState(sourceCommand, transform);
            if (stroke.IsValid)
            {
                var retainedPen = stroke.RetainedThickness == pen.Thickness
                    ? pen
                    : CreatePenWithThickness(pen, stroke.RetainedThickness);
                CompilePathCommand(
                    new RenderCommand
                    {
                        Type = RenderCommandType.DrawPath,
                        Path = path,
                        Pen = retainedPen,
                        IsEdgeAliased = isEdgeAliased,
                        IsPenThicknessLocal = true,
                        GeometryCache = geometryCache
                    },
                    transform);
            }
            CommitPendingDrawCalls();
        }
        finally
        {
            RestoreStateAfterMaskCompilation(savedState);
        }

        int maskDrawCallCount = _drawCalls.Count - preDrawCallCount;
        var maskDrawCalls = RentMaskDrawCallList(maskDrawCallCount);
        for (int index = preDrawCallCount; index < _drawCalls.Count; index++)
            maskDrawCalls.Add(_drawCalls[index]);
        _drawCalls.RemoveRange(preDrawCallCount, maskDrawCallCount);

        var maskBounds = QuantizeMaskStorageBounds(
            IntersectWithActiveMask(
                GetBoundedMaskPixelBounds(bounds, transform)));
        var maskTexture = RentMaskTexture(maskBounds);
        MaskTextureState? previousState =
            _maskStack.Count > 0
                ? _maskStack.Peek()
                : null;
        _maskRenderPasses.Add(new MaskRenderPassInfo
        {
            MaskTexture = maskTexture,
            PreviousMaskTexture = previousState?.Texture,
            PreviousMaskBindGroupOverride =
                previousState?.AnalyticResource?.BindGroupPtr ?? 0,
            Bounds = maskBounds,
            TargetWidth = CurrentMaskTargetPixelWidthUInt,
            TargetHeight = CurrentMaskTargetPixelHeightUInt,
            DrawCalls = maskDrawCalls
        });
        _maskStack.Push(
            new MaskTextureState(maskTexture, maskBounds, null));
    }

    private MaskPixelBounds GetBoundedMaskPixelBounds(Rect logicalBounds, Matrix4x4 transform)
    {
        const float antialiasPaddingPixels = 2f;
        var normalizedTransform = transform == default ? Matrix4x4.Identity : transform;
        var transformedBounds = TransformMaskBounds(logicalBounds, normalizedTransform);
        var dpiScale = _currentDpiScale > 0f ? _currentDpiScale : 1f;

        float left = CurrentCanvasPixelX + transformedBounds.X * dpiScale - antialiasPaddingPixels;
        float top = CurrentCanvasPixelY + transformedBounds.Y * dpiScale - antialiasPaddingPixels;
        float right = CurrentCanvasPixelX + (transformedBounds.X + transformedBounds.Width) * dpiScale + antialiasPaddingPixels;
        float bottom = CurrentCanvasPixelY + (transformedBounds.Y + transformedBounds.Height) * dpiScale + antialiasPaddingPixels;

        if (!float.IsFinite(left) ||
            !float.IsFinite(top) ||
            !float.IsFinite(right) ||
            !float.IsFinite(bottom))
        {
            return GetFullMaskPixelBounds();
        }

        uint targetWidth = CurrentMaskTargetPixelWidthUInt;
        uint targetHeight = CurrentMaskTargetPixelHeightUInt;
        int x = Math.Clamp((int)MathF.Floor(left), 0, checked((int)targetWidth));
        int y = Math.Clamp((int)MathF.Floor(top), 0, checked((int)targetHeight));
        int rightEdge = Math.Clamp((int)MathF.Ceiling(right), 0, checked((int)targetWidth));
        int bottomEdge = Math.Clamp((int)MathF.Ceiling(bottom), 0, checked((int)targetHeight));

        if (rightEdge <= x || bottomEdge <= y)
        {
            return new MaskPixelBounds(0, 0, 1, 1);
        }

        return new MaskPixelBounds(
            (uint)x,
            (uint)y,
            (uint)(rightEdge - x),
            (uint)(bottomEdge - y));
    }

    internal static Rect TransformMaskBounds(Rect rect, Matrix4x4 transform)
    {
        Vector3 p0 = Vector3.Transform(
            new Vector3(rect.X, rect.Y, 0f),
            transform);
        Vector3 p1 = Vector3.Transform(
            new Vector3(rect.Right, rect.Y, 0f),
            transform);
        Vector3 p2 = Vector3.Transform(
            new Vector3(rect.X, rect.Bottom, 0f),
            transform);
        Vector3 p3 = Vector3.Transform(
            new Vector3(rect.Right, rect.Bottom, 0f),
            transform);
        float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
        float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
        float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
        float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
        return new Rect(minX, minY, maxX - minX, maxY - minY);
    }

    private MaskPixelBounds GetFullMaskPixelBounds()
    {
        return new MaskPixelBounds(
            0,
            0,
            CurrentMaskTargetPixelWidthUInt,
            CurrentMaskTargetPixelHeightUInt);
    }

    private MaskPixelBounds IntersectWithActiveMask(MaskPixelBounds bounds)
    {
        if (_maskStack.Count == 0)
        {
            return bounds;
        }

        var parent = _maskStack.Peek().Bounds;
        uint left = Math.Max(bounds.X, parent.X);
        uint top = Math.Max(bounds.Y, parent.Y);
        uint right = Math.Min(bounds.Right, parent.Right);
        uint bottom = Math.Min(bounds.Bottom, parent.Bottom);
        if (right <= left || bottom <= top)
        {
            return new MaskPixelBounds(0, 0, 1, 1);
        }

        return new MaskPixelBounds(left, top, right - left, bottom - top);
    }

    private MaskPixelBounds QuantizeMaskStorageBounds(MaskPixelBounds bounds)
    {
        const uint sizeQuantum = 16;
        uint targetWidth = CurrentMaskTargetPixelWidthUInt;
        uint targetHeight = CurrentMaskTargetPixelHeightUInt;
        uint width = Math.Min(targetWidth, RoundUpMaskDimension(bounds.Width, sizeQuantum));
        uint height = Math.Min(targetHeight, RoundUpMaskDimension(bounds.Height, sizeQuantum));
        uint x = Math.Min(bounds.X, targetWidth - width);
        uint y = Math.Min(bounds.Y, targetHeight - height);
        return new MaskPixelBounds(x, y, width, height);
    }

    private static uint RoundUpMaskDimension(uint value, uint quantum)
    {
        ulong rounded = ((ulong)Math.Max(1u, value) + quantum - 1UL) / quantum * quantum;
        return checked((uint)rounded);
    }

    private MaskCompilationState ResetStateForMaskCompilation()
    {
        var savedOpacityStack = RentStackSnapshot(_opacityStack, out var savedOpacityStackCount);
        GpuBlendMode[] savedBlendModeStack;
        int savedBlendModeStackCount;
        try { savedBlendModeStack = RentStackSnapshot(_blendModeStack, out savedBlendModeStackCount); }
        catch
        {
            ReturnStackSnapshot(savedOpacityStack, savedOpacityStackCount);
            throw;
        }
        var savedState = new MaskCompilationState(
            _activeOpacity,
            savedOpacityStack,
            savedOpacityStackCount,
            _activeBlendMode,
            savedBlendModeStack,
            savedBlendModeStackCount);
        _activeOpacity = 1.0f;
        _opacityStack.Clear();
        _activeBlendMode = GpuBlendMode.SrcOver;
        _blendModeStack.Clear();
        return savedState;
    }

    private void RestoreStateAfterMaskCompilation(MaskCompilationState savedState)
    {
        try
        {
            _activeOpacity = savedState.ActiveOpacity;
            RestoreStack(ref _opacityStack, savedState.OpacityStack, savedState.OpacityStackCount);

            _activeBlendMode = savedState.ActiveBlendMode;
            RestoreStack(ref _blendModeStack, savedState.BlendModeStack, savedState.BlendModeStackCount);
        }
        finally
        {
            ReturnStackSnapshot(savedState.OpacityStack, savedState.OpacityStackCount);
            ReturnStackSnapshot(savedState.BlendModeStack, savedState.BlendModeStackCount);
        }
    }

    private readonly record struct MaskCompilationState(
        float ActiveOpacity,
        float[] OpacityStack,
        int OpacityStackCount,
        GpuBlendMode ActiveBlendMode,
        GpuBlendMode[] BlendModeStack,
        int BlendModeStackCount);

    private void PopGeometryMask()
    {
        CommitPendingDrawCalls();
        if (_maskStack.Count > 0)
        {
            var popped = _maskStack.Pop();
            if (popped.Texture != null)
            {
                _masksToReturnToPool.Add(popped.Texture);
            }
            if (popped.AnalyticResource != null)
            {
                _analyticMasksToReturnToPool.Add(
                    popped.AnalyticResource);
            }
        }
    }

    private void PopOpacityMaskValue()
    {
        CommitPendingDrawCalls();
        if (_maskStack.Count > 0)
        {
            var popped = _maskStack.Pop();
            if (popped.Texture != null)
            {
                _masksToReturnToPool.Add(popped.Texture);
            }
            if (popped.AnalyticResource != null)
            {
                _analyticMasksToReturnToPool.Add(
                    popped.AnalyticResource);
            }
        }
    }

    private void ExecuteMaskRenderPasses(CommandEncoder* encoder)
    {
        _lastMaskRenderPassCount = _maskRenderPasses.Count;
        _lastMaskRenderDrawCallCount = 0;
        _lastMaskCopyBytes = 0;
        if (_maskRenderPasses.Count == 0) return;

        var maskPassCount = _maskRenderPasses.Count;
        for (var maskPassIndex = 0; maskPassIndex < maskPassCount; maskPassIndex++)
        {
            var maskPass = _maskRenderPasses[maskPassIndex];
            var renderTarget = maskPass.MaskTexture;
            if (!_maskRenderResources.TryGetValue(
                    maskPass.MaskTexture,
                    out var renderResource))
            {
                throw new InvalidOperationException(
                    "Bounded mask render resources were not prepared before upload encoding.");
            }
            var targetView = renderTarget.ViewPtr;

            var colorAttachment = new RenderPassColorAttachment
            {
                View = targetView,
                ResolveTarget = null,
                LoadOp = LoadOp.Clear,
                StoreOp = StoreOp.Store,
                ClearValue = new Color { R = 0, G = 0, B = 0, A = 0 }
            };

            var passDesc = new RenderPassDescriptor
            {
                ColorAttachmentCount = 1,
                ColorAttachments = &colorAttachment,
                DepthStencilAttachment = null
            };

            var pass = _context.Api.CommandEncoderBeginRenderPass(encoder, &passDesc);
            ApplyRenderPassViewport(
                pass,
                renderTarget.Width,
                renderTarget.Height,
                useRenderTargetViewport: false);

            BindGroup* maskBindGroup =
                maskPass.PreviousMaskBindGroupOverride != 0
                    ? (BindGroup*)maskPass.PreviousMaskBindGroupOverride
                    : GetMaskBindGroup(
                        maskPass.PreviousMaskTexture,
                        isOffscreen: true);

            DrawCallType? currentType = null;
            byte? currentVectorPipelineKind = null;

            var maskDrawCalls = maskPass.DrawCalls;
            var maskDrawCallCount = maskDrawCalls.Count;
            _lastMaskRenderDrawCallCount += maskDrawCallCount;
            for (var drawCallIndex = 0; drawCallIndex < maskDrawCallCount; drawCallIndex++)
            {
                var dc = maskDrawCalls[drawCallIndex];
                if (!ApplyMaskDrawCallScissor(pass, dc, maskPass))
                {
                    continue;
                }

                if (dc.Type == DrawCallType.Vector)
                {
                    var vectorPipelineKind = GetVectorPipelineKind(dc);
                    if (currentType != DrawCallType.Vector ||
                        currentVectorPipelineKind != vectorPipelineKind)
                    {
                        var activePipeline = GetVectorPipeline(
                            dc,
                            isOffscreen: true,
                            overrideFormat: TextureFormat.R8Unorm);
                        _context.Api.RenderPassEncoderSetPipeline(pass, activePipeline);
                        _context.Api.RenderPassEncoderSetBindGroup(
                            pass,
                            0,
                            (BindGroup*)renderResource.VectorUniformBindGroupPtr,
                            0,
                            null);
                        fixed (BindGroup** pPathAtlas = &_pathAtlasBindGroupOffscreen)
                        {
                            _context.Api.RenderPassEncoderSetBindGroup(pass, 1, *pPathAtlas, 0, null);
                        }
                        _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);

                        var buffer = _vectorVertexBuffer.BufferPtr;
                        _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, 0, _vectorVertexBuffer.Size);
                        _context.Api.RenderPassEncoderSetIndexBuffer(pass, _vectorIndexBuffer.BufferPtr, IndexFormat.Uint32, 0, _vectorIndexBuffer.Size);
                        currentType = DrawCallType.Vector;
                        currentVectorPipelineKind = vectorPipelineKind;
                    }
                    _context.Api.RenderPassEncoderDrawIndexed(pass, dc.IndexCount, 1, dc.IndexStart, 0, 0);
                }
                else if (dc.Type == DrawCallType.Text)
                {
                    if (currentType != DrawCallType.Text)
                    {
                        var activePipeline = GetPipeline(dc.Type, dc.BlendMode, isOffscreen: true, overrideFormat: TextureFormat.R8Unorm);
                        _context.Api.RenderPassEncoderSetPipeline(pass, activePipeline);
                        _context.Api.RenderPassEncoderSetBindGroup(
                            pass,
                            0,
                            (BindGroup*)renderResource.TextUniformBindGroupPtr,
                            0,
                            null);
                        fixed (BindGroup** pAtlas = &_atlasBindGroupOffscreen)
                        {
                            _context.Api.RenderPassEncoderSetBindGroup(pass, 1, *pAtlas, 0, null);
                        }
                        _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);

                        currentType = DrawCallType.Text;
                    }

                    var buffer = _textVertexBuffer.BufferPtr;
                    var textVertexOffset = (ulong)dc.IndexStart * GlyphInstanceStride;
                    var textVertexSize = (ulong)dc.IndexCount * GlyphInstanceStride;
                    _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, textVertexOffset, textVertexSize);
                    _context.Api.RenderPassEncoderDraw(pass, 6, dc.IndexCount, 0, 0);
                }
                else if (dc.Type == DrawCallType.HintedGlyphPaint)
                {
                    EncodeHintedGlyphPaint(pass, dc, isOffscreen: true,
                        (BindGroup*)renderResource.HintedGlyphPaintUniformBindGroupPtr,
                        maskBindGroup, overrideFormat: TextureFormat.R8Unorm);
                    currentType = DrawCallType.HintedGlyphPaint;
                    currentVectorPipelineKind = null;
                }
                else if (dc.Type == DrawCallType.Texture && IsTextureBindable(dc.Texture))
                {
                    var texture = dc.Texture!;
                    var activePipeline = GetPipeline(
                        dc.Type,
                        dc.BlendMode,
                        isOffscreen: true,
                        overrideFormat: TextureFormat.R8Unorm,
                        textureAlphaMode: dc.TextureAlphaMode);
                    _context.Api.RenderPassEncoderSetPipeline(pass, activePipeline);
                    _context.Api.RenderPassEncoderSetBindGroup(
                        pass,
                        0,
                        (BindGroup*)renderResource.TextureUniformBindGroupPtr,
                        0,
                        null);
                    var buffer = _textureVertexBuffer.BufferPtr;
                    _context.Api.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, 0, _textureVertexBuffer.Size);
                    _context.Api.RenderPassEncoderSetIndexBuffer(pass, _textureIndexBuffer.BufferPtr, IndexFormat.Uint32, 0, _textureIndexBuffer.Size);
                    currentType = DrawCallType.Texture;

                    _context.Api.RenderPassEncoderSetBindGroup(pass, 2, maskBindGroup, 0, null);

                    var cachedBg = GetOrCreatePersistentTextureBindGroup(
                        texture,
                        isOffscreen: true,
                        dc.TextureSamplingMode,
                        dc.TextureMaxAnisotropy,
                        dc.TextureAddressModeU,
                        dc.TextureAddressModeV,
                        _textureBindGroupLayoutOffscreen);

                    var bindGroup = (BindGroup*)cachedBg.BindGroupPtr;
                    _context.Api.RenderPassEncoderSetBindGroup(pass, 1, bindGroup, 0, null);
                    _context.Api.RenderPassEncoderDrawIndexed(pass, dc.IndexCount, 1, dc.IndexStart, 0, 0);
                }
            }

            _context.Api.RenderPassEncoderEnd(pass);
            _context.Api.RenderPassEncoderRelease(pass);
        }
    }

    private void PrepareMaskRenderResourceUploads()
    {
        // Algorithm: append each bounded mask's fixed-size uniforms to the
        // frame's existing mapped upload arena before buffer-copy encoding.
        // Work is O(M), storage is O(M) inside the already bounded arena, and
        // native WebGPU performs no queue-write staging allocation for these
        // uniforms, where M is the number of mask passes in the frame.
        var maskPassCount = _maskRenderPasses.Count;
        for (var maskPassIndex = 0;
             maskPassIndex < maskPassCount;
             maskPassIndex++)
        {
            MaskRenderPassInfo maskPass = _maskRenderPasses[maskPassIndex];
            MaskRenderResource resource =
                GetOrCreateMaskRenderResource(maskPass.MaskTexture);
            EnsureMaskRenderBindGroups(resource, maskPass.DrawCalls);
            GpuUniforms uniforms = CreateMaskRenderUniforms(maskPass);
            QueuePendingSceneUpload(
                resource.UniformBuffer,
                new ReadOnlySpan<GpuUniforms>(&uniforms, 1),
                0);
        }
    }

    private MaskRenderResource GetOrCreateMaskRenderResource(
        GpuTexture maskTexture)
    {
        if (!_maskRenderResources.TryGetValue(maskTexture, out var resource))
        {
            var uniformBuffer = new GpuBuffer(
                _context,
                (uint)Marshal.SizeOf<GpuUniforms>(),
                BufferUsage.Uniform | BufferUsage.CopyDst,
                "Bounded Mask Render Uniform Buffer");
            resource = new MaskRenderResource
            {
                UniformBuffer = uniformBuffer
            };
            _maskRenderResources.Add(maskTexture, resource);
        }

        return resource;
    }

    private void EnsureMaskRenderBindGroups(
        MaskRenderResource resource,
        List<CompositorDrawCall> drawCalls)
    {
        bool needsVector = false;
        bool needsText = false;
        bool needsTexture = false;
        bool needsHintedPaint = false;
        for (int index = 0; index < drawCalls.Count; index++)
        {
            switch (drawCalls[index].Type)
            {
                case DrawCallType.Vector:
                    needsVector = true;
                    break;
                case DrawCallType.Text:
                    needsText = true;
                    break;
                case DrawCallType.Texture:
                    needsTexture = true;
                    break;
                case DrawCallType.HintedGlyphPaint:
                    needsHintedPaint = true;
                    break;
            }
        }

        if (needsVector)
            EnsureMaskVectorUniformBindGroup(resource);
        if (needsText && resource.TextUniformBindGroupPtr == 0)
        {
            resource.TextUniformBindGroupPtr =
                CreateMaskRenderSceneStateBindGroup(
                    _textUniformBindGroupLayoutOffscreen,
                    resource);
        }
        if (needsTexture && resource.TextureUniformBindGroupPtr == 0)
        {
            resource.TextureUniformBindGroupPtr =
                CreateMaskRenderUniformBindGroup(
                    _textureUniformBindGroupLayoutOffscreen,
                    resource.UniformBuffer);
        }
        if (needsHintedPaint && resource.HintedGlyphPaintUniformBindGroupPtr == 0)
            resource.HintedGlyphPaintUniformBindGroupPtr = CreateHintedGlyphPaintUniformBindGroup(resource.UniformBuffer);
    }

    private int CountMaskRenderBindGroups()
    {
        int count = 0;
        foreach (MaskRenderResource resource in _maskRenderResources.Values)
        {
            if (resource.VectorUniformBindGroupPtr != 0)
                count++;
            if (resource.TextUniformBindGroupPtr != 0)
                count++;
            if (resource.TextureUniformBindGroupPtr != 0)
                count++;
            if (resource.HintedGlyphPaintUniformBindGroupPtr != 0)
                count++;
        }

        return count;
    }

    private nint CreateMaskRenderUniformBindGroup(
        BindGroupLayout* layout,
        GpuBuffer uniformBuffer)
    {
        var entry = new BindGroupEntry
        {
            Binding = 0,
            Buffer = uniformBuffer.BufferPtr,
            Offset = 0,
            Size = (uint)Marshal.SizeOf<GpuUniforms>()
        };
        var descriptor = new BindGroupDescriptor
        {
            Layout = layout,
            EntryCount = 1,
            Entries = &entry
        };
        var bindGroup = _context.Api.DeviceCreateBindGroup(
            _context.Device,
            &descriptor);
        if (bindGroup == null)
        {
            throw new InvalidOperationException(
                "Failed to create bounded mask render uniform bind group.");
        }

        return (nint)bindGroup;
    }

    private nint CreateMaskRenderSceneStateBindGroup(
        BindGroupLayout* layout,
        MaskRenderResource resource)
    {
        var entries = stackalloc BindGroupEntry[3];
        entries[0] = new BindGroupEntry
        {
            Binding = 0,
            Buffer = resource.UniformBuffer.BufferPtr,
            Offset = 0,
            Size = (uint)Marshal.SizeOf<GpuUniforms>()
        };
        entries[1] = new BindGroupEntry
        {
            Binding = 1,
            Buffer = _textStylesStorageBuffer.BufferPtr,
            Offset = 0,
            Size = _textStylesStorageBuffer.Size
        };
        entries[2] = new BindGroupEntry
        {
            Binding = 2,
            Buffer = _gradientStopsStorageBuffer.BufferPtr,
            Offset = 0,
            Size = _gradientStopsStorageBuffer.Size
        };
        var descriptor = new BindGroupDescriptor
        {
            Layout = layout,
            EntryCount = 3,
            Entries = entries
        };
        var bindGroup = _context.Api.DeviceCreateBindGroup(
            _context.Device,
            &descriptor);
        if (bindGroup == null)
        {
            throw new InvalidOperationException(
                "Failed to create bounded mask text scene-state bind group.");
        }

        return (nint)bindGroup;
    }

    private void EnsureMaskVectorUniformBindGroup(MaskRenderResource resource)
    {
        nint brushBufferPtr = (nint)_brushesStorageBuffer.BufferPtr;
        nint gradientStopBufferPtr = (nint)_gradientStopsStorageBuffer.BufferPtr;
        if (resource.VectorUniformBindGroupPtr != 0 &&
            resource.BrushBufferPtr == brushBufferPtr &&
            resource.BrushBufferSize == _brushesStorageBuffer.Size &&
            resource.GradientStopBufferPtr == gradientStopBufferPtr &&
            resource.GradientStopBufferSize == _gradientStopsStorageBuffer.Size)
        {
            return;
        }

        var entries = stackalloc BindGroupEntry[3];
        entries[0] = new BindGroupEntry
        {
            Binding = 0,
            Buffer = resource.UniformBuffer.BufferPtr,
            Offset = 0,
            Size = (uint)Marshal.SizeOf<GpuUniforms>()
        };
        entries[1] = new BindGroupEntry
        {
            Binding = 1,
            Buffer = _brushesStorageBuffer.BufferPtr,
            Offset = 0,
            Size = _brushesStorageBuffer.Size
        };
        entries[2] = new BindGroupEntry
        {
            Binding = 2,
            Buffer = _gradientStopsStorageBuffer.BufferPtr,
            Offset = 0,
            Size = _gradientStopsStorageBuffer.Size
        };
        var descriptor = new BindGroupDescriptor
        {
            Layout = _vectorUniformBindGroupLayoutOffscreen,
            EntryCount = 3,
            Entries = entries
        };
        var replacement = _context.Api.DeviceCreateBindGroup(
            _context.Device,
            &descriptor);
        if (replacement == null)
        {
            throw new InvalidOperationException(
                "Failed to create bounded mask vector uniform bind group.");
        }

        if (resource.VectorUniformBindGroupPtr != 0)
        {
            QueueBindGroupRelease(resource.VectorUniformBindGroupPtr);
        }
        resource.VectorUniformBindGroupPtr = (nint)replacement;
        resource.BrushBufferPtr = brushBufferPtr;
        resource.BrushBufferSize = _brushesStorageBuffer.Size;
        resource.GradientStopBufferPtr = gradientStopBufferPtr;
        resource.GradientStopBufferSize = _gradientStopsStorageBuffer.Size;
    }

    private GpuUniforms CreateMaskRenderUniforms(MaskRenderPassInfo maskPass)
    {
        // Algorithm: remap the already compiled full-target projection into the
        // bounded R8 attachment. This preserves world-space geometry and brush
        // coordinates while translating only clip-space output. Work and
        // storage are fixed O(1) per mask pass.
        float widthScale =
            CurrentCanvasPixelWidth / maskPass.Bounds.Width;
        float heightScale =
            CurrentCanvasPixelHeight / maskPass.Bounds.Height;
        var projection = _currentProjection;
        projection.M11 *= widthScale;
        projection.M22 *= heightScale;
        projection.M41 =
            (projection.M41 + 1f) * widthScale -
            1f -
            2f * (maskPass.Bounds.X - CurrentCanvasPixelX) /
                maskPass.Bounds.Width;
        projection.M42 =
            projection.M42 * heightScale +
            1f -
            heightScale +
            2f * (maskPass.Bounds.Y - CurrentCanvasPixelY) /
                maskPass.Bounds.Height;

        return new GpuUniforms
        {
            Projection = projection,
            Mvp = _hasGpuTransformsInFrame
                ? Matrix4x4.Identity
                : _currentProjection,
            View = _hasGpuTransformsInFrame
                ? _gpuTransformsCameraView
                : Matrix4x4.Identity,
            CanvasSize = new Vector2(
                maskPass.TargetWidth,
                maskPass.TargetHeight),
            DpiScale = _currentDpiScale,
            RenderOrigin = new Vector2(
                maskPass.Bounds.X,
                maskPass.Bounds.Y)
        };
    }

    private bool ApplyMaskDrawCallScissor(
        RenderPassEncoder* pass,
        CompositorDrawCall drawCall,
        MaskRenderPassInfo maskPass)
    {
        var bounds = maskPass.Bounds;
        if (!drawCall.ClipRect.HasValue)
        {
            _context.Api.RenderPassEncoderSetScissorRect(
                pass,
                0,
                0,
                bounds.Width,
                bounds.Height);
            return true;
        }

        if (!TryComputeScissorRect(
                drawCall.ClipRect.Value,
                _currentDpiScale,
                CurrentCanvasPixelXUInt,
                CurrentCanvasPixelYUInt,
                CurrentCanvasPixelWidthUInt,
                CurrentCanvasPixelHeightUInt,
                out uint x,
                out uint y,
                out uint width,
                out uint height))
        {
            return false;
        }

        uint right = x + width;
        uint bottom = y + height;
        uint clippedLeft = Math.Max(x, bounds.X);
        uint clippedTop = Math.Max(y, bounds.Y);
        uint clippedRight = Math.Min(right, bounds.Right);
        uint clippedBottom = Math.Min(bottom, bounds.Bottom);
        if (clippedRight <= clippedLeft ||
            clippedBottom <= clippedTop)
        {
            return false;
        }

        _context.Api.RenderPassEncoderSetScissorRect(
            pass,
            clippedLeft - bounds.X,
            clippedTop - bounds.Y,
            clippedRight - clippedLeft,
            clippedBottom - clippedTop);
        return true;
    }

    private unsafe WgpuBindGroupLayoutLease CreateVectorUniformLayout()
    {
        var entries = stackalloc BindGroupLayoutEntry[3];
        entries[0] = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Vertex | ShaderStage.Fragment,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                HasDynamicOffset = false,
                MinBindingSize = 0
            }
        };
        entries[1] = new BindGroupLayoutEntry
        {
            Binding = 1,
            Visibility = ShaderStage.Vertex | ShaderStage.Fragment,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.ReadOnlyStorage,
                HasDynamicOffset = false,
                MinBindingSize = 0
            }
        };
        entries[2] = new BindGroupLayoutEntry
        {
            Binding = 2,
            Visibility = ShaderStage.Fragment,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.ReadOnlyStorage,
                HasDynamicOffset = false,
                MinBindingSize = 0
            }
        };

        var desc = new BindGroupLayoutDescriptor
        {
            EntryCount = (UIntPtr)3,
            Entries = entries
        };

        return _context.AcquireSharedBindGroupLayout(
            BaseDeviceResourceKeys.VectorUniform,
            &desc);
    }

    private unsafe WgpuBindGroupLayoutLease CreateRetainedGlyphLayout()
    {
        var entries = stackalloc BindGroupLayoutEntry[4];
        entries[0] = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Vertex | ShaderStage.Fragment,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                HasDynamicOffset = false,
                MinBindingSize = 0
            }
        };
        entries[1] = new BindGroupLayoutEntry
        {
            Binding = 1,
            Visibility = ShaderStage.Fragment,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.ReadOnlyStorage,
                HasDynamicOffset = false,
                MinBindingSize = 0
            }
        };
        entries[2] = new BindGroupLayoutEntry
        {
            Binding = 2,
            Visibility = ShaderStage.Fragment,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.ReadOnlyStorage,
                HasDynamicOffset = false,
                MinBindingSize = 0
            }
        };
        entries[3] = new BindGroupLayoutEntry
        {
            Binding = 3,
            Visibility = ShaderStage.Vertex,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.ReadOnlyStorage,
                HasDynamicOffset = false,
                MinBindingSize = 0
            }
        };

        var descriptor = new BindGroupLayoutDescriptor
        {
            EntryCount = 4,
            Entries = entries
        };
        return _context.AcquireSharedBindGroupLayout(
            BaseDeviceResourceKeys.RetainedGlyph,
            &descriptor);
    }

    private unsafe WgpuBindGroupLayoutLease CreateUniformOnlyLayout()
    {
        var entry = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Vertex | ShaderStage.Fragment,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                HasDynamicOffset = false,
                MinBindingSize = 0
            }
        };

        var desc = new BindGroupLayoutDescriptor
        {
            EntryCount = (UIntPtr)1,
            Entries = &entry
        };

        return _context.AcquireSharedBindGroupLayout(
            BaseDeviceResourceKeys.UniformOnly,
            &desc);
    }

    private unsafe WgpuBindGroupLayoutLease CreateSamplerTextureLayout()
    {
        var entries = stackalloc BindGroupLayoutEntry[2];
        entries[0] = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Fragment,
            Sampler = new SamplerBindingLayout
            {
                Type = SamplerBindingType.Filtering
            }
        };
        entries[1] = new BindGroupLayoutEntry
        {
            Binding = 1,
            Visibility = ShaderStage.Fragment,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.Float,
                ViewDimension = TextureViewDimension.Dimension2D,
                Multisampled = false
            }
        };

        var desc = new BindGroupLayoutDescriptor
        {
            EntryCount = (UIntPtr)2,
            Entries = entries
        };

        return _context.AcquireSharedBindGroupLayout(
            BaseDeviceResourceKeys.SamplerTexture,
            &desc);
    }

    private unsafe WgpuBindGroupLayoutLease CreateMaskSamplerTextureLayout()
    {
        var entries = stackalloc BindGroupLayoutEntry[3];
        entries[0] = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Fragment,
            Sampler = new SamplerBindingLayout
            {
                Type = SamplerBindingType.Filtering
            }
        };
        entries[1] = new BindGroupLayoutEntry
        {
            Binding = 1,
            Visibility = ShaderStage.Fragment,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.Float,
                ViewDimension = TextureViewDimension.Dimension2D,
                Multisampled = false
            }
        };
        entries[2] = new BindGroupLayoutEntry
        {
            Binding = 2,
            Visibility = ShaderStage.Fragment,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                HasDynamicOffset = false,
                MinBindingSize = (ulong)Marshal.SizeOf<MaskSamplingUniforms>()
            }
        };

        var desc = new BindGroupLayoutDescriptor
        {
            EntryCount = (UIntPtr)3,
            Entries = entries
        };

        return _context.AcquireSharedBindGroupLayout(
            BaseDeviceResourceKeys.MaskSamplerTexture,
            &desc);
    }

    private unsafe WgpuBindGroupLayoutLease CreateTextAtlasLayout()
    {
        var entries = stackalloc BindGroupLayoutEntry[3];
        entries[0] = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Fragment,
            Sampler = new SamplerBindingLayout
            {
                Type = SamplerBindingType.Filtering
            }
        };
        entries[1] = new BindGroupLayoutEntry
        {
            Binding = 1,
            Visibility = ShaderStage.Fragment,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.Float,
                ViewDimension = TextureViewDimension.Dimension2D,
                Multisampled = false
            }
        };
        entries[2] = new BindGroupLayoutEntry
        {
            Binding = 2,
            Visibility = ShaderStage.Fragment,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.Float,
                ViewDimension = TextureViewDimension.Dimension2D,
                Multisampled = false
            }
        };

        var desc = new BindGroupLayoutDescriptor
        {
            EntryCount = (UIntPtr)3,
            Entries = entries
        };

        return _context.AcquireSharedBindGroupLayout(
            BaseDeviceResourceKeys.TextAtlas,
            &desc);
    }
}

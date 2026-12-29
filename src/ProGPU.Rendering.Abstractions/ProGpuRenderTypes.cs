using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Rendering.Abstractions;

/// <summary>
/// Selectable rendering and retained-compositor backend kinds for ProGPU hosts.
/// </summary>
public enum ProGpuRenderBackendKind : uint
{
    Auto = 0,
    FerroUISkia = 1,
    FerroUIVelloCpu = 2,
    FerroUIVelloHybrid = 3,
    FerroUIVelloGpu = 4,
    FerroUIDirect2D = 5,
    FerroUIQuartz = 6,
    FerroUIProGpu = 7,
    FerroUIProGpuRust = 8,
    ProGpuWebGpu = 9,
    Headless = 10,
    FerroUISkiaGraphite = 11,
}

public enum ProGpuVisualKind : uint
{
    Container = 0,
    DrawList = 1,
    SolidColor = 2,
    Layer = 3,
}

public enum ProGpuPathVerb : byte
{
    MoveTo = 0,
    LineTo = 1,
    QuadTo = 2,
    CubicTo = 3,
    ArcTo = 4,
    Close = 5,
}

public enum ProGpuFillRule : uint
{
    EvenOdd = 0,
    NonZero = 1,
}

public enum ProGpuGeometryCombineMode : uint
{
    Union = 0,
    Intersect = 1,
    Xor = 2,
    Exclude = 3,
}

[Flags]
public enum ProGpuCompositorFlags : uint
{
    None = 0,
    DisableDirtyRects = 1u << 0,
    DisableOcclusion = 1u << 1,
    ForceFullRedraw = 1u << 2,
}

public enum ProGpuAnimProperty : uint
{
    All = 0,
    X = 1,
    Y = 2,
    Width = 3,
    Height = 4,
    Opacity = 5,
    TranslateX = 6,
    TranslateY = 7,
    ScaleX = 8,
    ScaleY = 9,
    RotationRad = 10,
}

public enum ProGpuEasingKind : uint
{
    Linear = 0,
    EaseInQuad = 1,
    EaseOutQuad = 2,
    EaseInOutQuad = 3,
    EaseInCubic = 4,
    EaseOutCubic = 5,
    EaseInOutCubic = 6,
    EaseOutExpo = 7,
}

public enum ProGpuLineCap : uint
{
    Flat = 0,
    Round = 1,
    Square = 2,
}

public enum ProGpuLineJoin : uint
{
    Miter = 0,
    Bevel = 1,
    Round = 2,
}

public enum ProGpuGradientSpread : uint
{
    Pad = 0,
    Reflect = 1,
    Repeat = 2,
}

public enum ProGpuBlendMode : uint
{
    SourceOver = 1,
    Source = 2,
    Destination = 3,
    DestinationOver = 4,
    SourceIn = 5,
    DestinationIn = 6,
    SourceOut = 7,
    DestinationOut = 8,
    SourceAtop = 9,
    DestinationAtop = 10,
    Xor = 11,
    Plus = 12,
    Screen = 13,
    Overlay = 14,
    Darken = 15,
    Lighten = 16,
    ColorDodge = 17,
    ColorBurn = 18,
    HardLight = 19,
    SoftLight = 20,
    Difference = 21,
    Exclusion = 22,
    Multiply = 23,
    Hue = 24,
    Saturation = 25,
    Color = 26,
    Luminosity = 27,
}

[Flags]
public enum ProGpuUiQuadFlags : uint
{
    None = 0,
    HasFill = 1u << 0,
    HasBorder = 1u << 1,
    HasClip = 1u << 2,
    IsRounded = 1u << 3,
}

/// <summary>
/// Packed <c>0xRRGGBBAA</c> color helpers matching the FerroUI Host C ABI convention.
/// </summary>
public static class ProGpuRgbaColor
{
    public const uint Transparent = 0x00000000u;
    public const uint Black = 0x000000FFu;
    public const uint White = 0xFFFFFFFFu;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint FromRgba(byte r, byte g, byte b, byte a = 255)
        => ((uint)r << 24) | ((uint)g << 16) | ((uint)b << 8) | a;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Unpack(uint rgba8, out byte r, out byte g, out byte b, out byte a)
    {
        r = (byte)((rgba8 >> 24) & 0xFFu);
        g = (byte)((rgba8 >> 16) & 0xFFu);
        b = (byte)((rgba8 >> 8) & 0xFFu);
        a = (byte)(rgba8 & 0xFFu);
    }
}

/// <summary>
/// 8-byte sequential linear gradient stop matching <c>FerroHostGradientStop</c> bit-for-bit.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct ProGpuGradientStop
{
    public readonly float Offset;
    public readonly uint Rgba8;

    public ProGpuGradientStop(float offset, uint rgba8)
    {
        Offset = offset;
        Rgba8 = rgba8;
    }
}

/// <summary>
/// 120-byte GPU-aligned UI quad primitive matching <c>FerroHostUiQuad</c> bit-for-bit
/// for zero-copy batch encoding.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct ProGpuUiQuad
{
    public float BoundsX;
    public float BoundsY;
    public float BoundsWidth;
    public float BoundsHeight;

    public float RadiusTopLeft;
    public float RadiusTopRight;
    public float RadiusBottomRight;
    public float RadiusBottomLeft;

    public float FillR;
    public float FillG;
    public float FillB;
    public float FillA;

    public float BorderR;
    public float BorderG;
    public float BorderB;
    public float BorderA;

    public float ClipX;
    public float ClipY;
    public float ClipWidth;
    public float ClipHeight;

    public float M11;
    public float M12;
    public float M21;
    public float M22;
    public float M31;
    public float M32;

    public float BorderWidth;
    public float Opacity;
    public uint DrawOrder;
    public ProGpuUiQuadFlags Flags;

    public static ProGpuUiQuad CreateSolidRect(
        float x,
        float y,
        float width,
        float height,
        float r,
        float g,
        float b,
        float a = 1f,
        float opacity = 1f) => new()
    {
        BoundsX = x,
        BoundsY = y,
        BoundsWidth = width,
        BoundsHeight = height,
        FillR = r,
        FillG = g,
        FillB = b,
        FillA = a,
        M11 = 1f,
        M22 = 1f,
        Opacity = opacity,
        Flags = ProGpuUiQuadFlags.HasFill,
    };
}

public readonly record struct ProGpuRectF(float X, float Y, float Width, float Height);

public readonly record struct ProGpuTextMetrics(
    float Width,
    float Height,
    float Ascent,
    float Descent,
    float LineHeight,
    uint LineCount);

public readonly record struct ProGpuFrameStats(
    uint DirtyRectCount,
    uint VisualsRendered,
    uint VisualsCulled,
    uint DrawOpsExecuted,
    ulong FrameTimeUs,
    uint ActiveAnimations,
    bool FullRedraw);

public readonly record struct ProGpuHitTestResult(
    uint VisualId,
    ulong UserTag,
    float LocalX,
    float LocalY);

public readonly record struct ProGpuRendererOptions(
    uint Flags = 0u,
    ulong MaxGpuCacheBytes = 0UL)
{
    public static ProGpuRendererOptions Default => new(0u, 0UL);
}

public readonly record struct ProGpuCompositorOptions(
    ProGpuCompositorFlags Flags = ProGpuCompositorFlags.None,
    uint MaxDirtyRects = 0u)
{
    public static ProGpuCompositorOptions Default => new(ProGpuCompositorFlags.None, 0u);
}

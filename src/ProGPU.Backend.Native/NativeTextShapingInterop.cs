using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace ProGPU.Backend.Native;

/// <summary>
/// Caller-owned inputs for one synchronous native OpenType shaping run.
/// No span is retained after a requirements or shape call returns.
/// </summary>
public readonly ref struct NativeTextShapeInput
{
    public NativeTextShapeInput(
        ReadOnlySpan<byte> fontData,
        ReadOnlySpan<NativeTextScalar> input,
        uint faceIndex = 0,
        NativeTextDirection direction = NativeTextDirection.Unspecified,
        uint unicodeScript = 0,
        uint language = 0,
        NativeTextClusterLevel clusterLevel = NativeTextClusterLevel.MonotoneGraphemes,
        NativeTextBufferFlags bufferFlags = NativeTextBufferFlags.None,
        ReadOnlySpan<NativeTextFeature> features = default,
        ReadOnlySpan<short> normalizedCoordinates = default,
        ReadOnlySpan<byte> normalizationData = default,
        ReadOnlySpan<NativeTextScalar> preContext = default,
        ReadOnlySpan<NativeTextScalar> postContext = default,
        NativeTextShapeFlags flags = NativeTextShapeFlags.ZeroMarkAdvances,
        uint alternateValue = 1)
    {
        FontData = fontData;
        Input = input;
        FaceIndex = faceIndex;
        Direction = direction;
        UnicodeScript = unicodeScript;
        Language = language;
        ClusterLevel = clusterLevel;
        BufferFlags = bufferFlags;
        Features = features;
        NormalizedCoordinates = normalizedCoordinates;
        NormalizationData = normalizationData;
        PreContext = preContext;
        PostContext = postContext;
        Flags = flags;
        AlternateValue = alternateValue;
    }

    public ReadOnlySpan<byte> FontData { get; }
    public ReadOnlySpan<NativeTextScalar> Input { get; }
    public uint FaceIndex { get; }
    public NativeTextDirection Direction { get; }
    public uint UnicodeScript { get; }
    public uint Language { get; }
    public NativeTextClusterLevel ClusterLevel { get; }
    public NativeTextBufferFlags BufferFlags { get; }
    public ReadOnlySpan<NativeTextFeature> Features { get; }
    public ReadOnlySpan<short> NormalizedCoordinates { get; }
    public ReadOnlySpan<byte> NormalizationData { get; }
    public ReadOnlySpan<NativeTextScalar> PreContext { get; }
    public ReadOnlySpan<NativeTextScalar> PostContext { get; }
    public NativeTextShapeFlags Flags { get; }
    public uint AlternateValue { get; }
}

/// <summary>
/// Batched, allocation-free C# binding for the ProGPU C++ text shaper.
/// </summary>
public static unsafe class NativeTextShapingInterop
{
    /// <summary>
    /// Resolves native contextual digit selection without changing source text.
    /// Each UTF-16 unit receives the Arabic-strong context after its scalar (0 or 1).
    /// Hard line boundaries reset to <paramref name="initialArabicContext"/>.
    /// Returns the final context for a following chunk in the same hard segment.
    /// </summary>
    public static bool ResolveDigitContext(ReadOnlySpan<char> text,
        bool initialArabicContext, Span<byte> substitutionContext)
    {
        ValidateDigitContextSpans(text, substitutionContext);
        byte finalContext = 0;
        fixed (char* textPointer = text)
        fixed (byte* contextPointer = substitutionContext)
        {
            NativeRendererStatus status = NativeMethods.ResolveTextDigitContext(
                textPointer, checked((uint)text.Length), initialArabicContext ? (byte)1 : (byte)0,
                contextPointer, checked((uint)substitutionContext.Length), &finalContext);
            if (status != NativeRendererStatus.Success)
                throw new ArgumentException($"Native digit context resolution failed with {status}.", nameof(text));
        }
        return finalContext != 0;
    }

    /// <summary>
    /// Also resolves native grapheme starts in the original UTF-16 frame: one
    /// at a cluster start, zero inside it. Context may change inside a cluster;
    /// source font/style partitioning must respect the separate start mask.
    /// </summary>
    public static bool ResolveDigitContext(ReadOnlySpan<char> text,
        bool initialArabicContext, Span<byte> substitutionContext, Span<byte> graphemeStarts)
    {
        ValidateDigitContextSpans(text, substitutionContext);
        if (graphemeStarts.Length < text.Length)
            throw new ArgumentException("Grapheme starts must cover the complete UTF-16 input.", nameof(graphemeStarts));
        if (MemoryMarshal.AsBytes(text).Overlaps(graphemeStarts) ||
            substitutionContext.Overlaps(graphemeStarts))
            throw new ArgumentException("Grapheme starts must not overlap source or context storage.", nameof(graphemeStarts));
        byte finalContext = 0;
        fixed (char* textPointer = text)
        fixed (byte* contextPointer = substitutionContext)
        fixed (byte* graphemePointer = graphemeStarts)
        {
            NativeRendererStatus status = NativeMethods.ResolveTextDigitContextWithGraphemes(
                textPointer, checked((uint)text.Length), initialArabicContext ? (byte)1 : (byte)0,
                contextPointer, checked((uint)substitutionContext.Length),
                graphemePointer, checked((uint)graphemeStarts.Length), &finalContext);
            if (status != NativeRendererStatus.Success)
                throw new ArgumentException($"Native digit/grapheme context resolution failed with {status}.", nameof(text));
        }
        return finalContext != 0;
    }

    private static void ValidateDigitContextSpans(ReadOnlySpan<char> text, Span<byte> substitutionContext)
    {
        if (substitutionContext.Length < text.Length)
            throw new ArgumentException("Digit context output must cover the complete UTF-16 input.", nameof(substitutionContext));
        if (MemoryMarshal.AsBytes(text).Overlaps(substitutionContext))
            throw new ArgumentException("Digit context output must not overlap source text.", nameof(substitutionContext));
    }

    /// <summary>
    /// Resolves a BCP-47 language to the exact OpenType language-system tag used
    /// by the C++ shaper. The borrowed UTF-8 input is never retained.
    /// </summary>
    public static uint ResolveLanguageTag(ReadOnlySpan<char> language)
    {
        int byteCount = Encoding.UTF8.GetByteCount(language);
        if (byteCount > 255)
            throw new ArgumentException("A BCP-47 language tag cannot exceed 255 UTF-8 bytes.", nameof(language));
        byte[]? rented = null;
        Span<byte> utf8 = byteCount <= 64
            ? stackalloc byte[byteCount]
            : (rented = ArrayPool<byte>.Shared.Rent(byteCount)).AsSpan(0, byteCount);
        try
        {
            int written = Encoding.UTF8.GetBytes(language, utf8);
            uint tag = 0;
            fixed (byte* pointer = utf8)
            {
                NativeRendererStatus status = NativeMethods.ResolveTextLanguageTag(
                    pointer, checked((nuint)written), &tag);
                if (status != NativeRendererStatus.Success)
                    throw new InvalidOperationException($"Native text language resolution failed with {status}.");
            }
            return tag;
        }
        finally
        {
            if (rented != null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static NativeRendererStatus GetRequirements(
        in NativeTextShapeInput input,
        out NativeTextShapeRequirements requirements)
    {
        requirements = new NativeTextShapeRequirements
        {
            StructSize = (uint)Unsafe.SizeOf<NativeTextShapeRequirements>()
        };
        fixed (byte* fontData = input.FontData)
        fixed (NativeTextScalar* scalars = input.Input)
        fixed (NativeTextScalar* preContext = input.PreContext)
        fixed (NativeTextScalar* postContext = input.PostContext)
        fixed (NativeTextFeature* features = input.Features)
        fixed (short* coordinates = input.NormalizedCoordinates)
        fixed (byte* normalizationData = input.NormalizationData)
        fixed (NativeTextShapeRequirements* requirementsPtr = &requirements)
        {
            NativeTextShapeRequest request = CreateRequest(
                in input,
                fontData,
                scalars,
                preContext,
                postContext,
                features,
                coordinates,
                normalizationData);
            return NativeMethods.GetTextShapeRequirements(
                &request,
                requirementsPtr);
        }
    }

    public static NativeRendererStatus Shape(
        in NativeTextShapeInput input,
        Span<NativeTextShapingGlyph> glyphs,
        Span<byte> scratch,
        out NativeTextShapeResult result)
    {
        result = new NativeTextShapeResult
        {
            StructSize = (uint)Unsafe.SizeOf<NativeTextShapeResult>()
        };
        fixed (byte* fontData = input.FontData)
        fixed (NativeTextScalar* scalars = input.Input)
        fixed (NativeTextScalar* preContext = input.PreContext)
        fixed (NativeTextScalar* postContext = input.PostContext)
        fixed (NativeTextFeature* features = input.Features)
        fixed (short* coordinates = input.NormalizedCoordinates)
        fixed (byte* normalizationData = input.NormalizationData)
        fixed (NativeTextShapingGlyph* glyphOutput = glyphs)
        fixed (byte* scratchData = scratch)
        fixed (NativeTextShapeResult* resultPtr = &result)
        {
            NativeTextShapeRequest request = CreateRequest(
                in input,
                fontData,
                scalars,
                preContext,
                postContext,
                features,
                coordinates,
                normalizationData);
            return NativeMethods.ShapeText(
                &request,
                glyphOutput,
                checked((uint)glyphs.Length),
                scratchData,
                checked((nuint)scratch.Length),
                resultPtr);
        }
    }

    internal static NativeTextShapeRequest CreateRequest(
        in NativeTextShapeInput input,
        byte* fontData,
        NativeTextScalar* scalars,
        NativeTextScalar* preContext,
        NativeTextScalar* postContext,
        NativeTextFeature* features,
        short* coordinates,
        byte* normalizationData,
        bool includeOwnedResources = true) => new()
    {
        StructSize = (uint)Unsafe.SizeOf<NativeTextShapeRequest>(),
        AbiVersion = NativeMethods.AbiVersion,
        FontData = includeOwnedResources ? (nuint)fontData : 0,
        FontSize = includeOwnedResources ? checked((nuint)input.FontData.Length) : 0,
        FaceIndex = input.FaceIndex,
        Flags = (uint)input.Flags,
        Input = (nuint)scalars,
        InputCount = checked((uint)input.Input.Length),
        PreContext = (nuint)preContext,
        PreContextCount = checked((uint)input.PreContext.Length),
        PostContext = (nuint)postContext,
        PostContextCount = checked((uint)input.PostContext.Length),
        Features = (nuint)features,
        FeatureCount = checked((uint)input.Features.Length),
        NormalizedCoordinates = (nuint)coordinates,
        NormalizedCoordinateCount = checked((uint)input.NormalizedCoordinates.Length),
        NormalizationData = includeOwnedResources ? (nuint)normalizationData : 0,
        NormalizationDataSize = includeOwnedResources
            ? checked((nuint)input.NormalizationData.Length)
            : 0,
        UnicodeScript = input.UnicodeScript,
        Language = input.Language,
        Direction = (uint)input.Direction,
        ClusterLevel = (uint)input.ClusterLevel,
        BufferFlags = (uint)input.BufferFlags,
        AlternateValue = input.AlternateValue
    };
}

public readonly record struct NativeTextParagraphOptions(
    float Scale,
    float MaximumWidth = 0,
    float LineHeight = 0,
    uint MaximumLines = 0,
    NativeTextTrimming Trimming = NativeTextTrimming.None,
    NativeTextAlignment Alignment = NativeTextAlignment.Left,
    uint EllipsisGlyphId = 0,
    float EllipsisAdvance = 0);

/// <summary>
/// Owns an immutable native font snapshot and reusable OpenType plan storage.
/// Create once per font/variation domain and reuse it for stable shaping and
/// complete bidi-aware paragraph layout runs.
/// Operations on one context are serialized because native plans are mutable.
/// Disposal waits for another thread's active operation; no pointer is destroyed
/// while that operation is in flight. Separate contexts can execute in parallel.
/// </summary>
public sealed unsafe partial class NativeTextShapingContext : IDisposable
{
    private sealed class SharedFontPin
    {
        private MemoryHandle _handle;
        private int _released;

        public SharedFontPin(ReadOnlyMemory<byte> memory)
        {
            _handle = memory.Pin();
        }

        public byte* Pointer => (byte*)_handle.Pointer;

        public void Release()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _handle.Dispose();
            }
        }
    }

    private static readonly nint s_releaseSharedFontPinAddress =
        (nint)(delegate* unmanaged[Cdecl]<nint, void>)&ReleaseSharedFontPin;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ReleaseSharedFontPin(nint fontOwner)
    {
        if (fontOwner == 0)
        {
            return;
        }

        GCHandle gcHandle = GCHandle.FromIntPtr(fontOwner);
        try
        {
            if (gcHandle.Target is SharedFontPin pin)
            {
                pin.Release();
            }
        }
        finally
        {
            gcHandle.Free();
        }
    }

    private readonly NativeTextContextOwner _owner;

    private NativeTextShapingContext(nint context)
    {
        try { _owner = new NativeTextContextOwner(context, NativeMethods.DestroyTextContext); }
        catch
        {
            NativeMethods.DestroyTextContext(context);
            throw;
        }
    }

    public NativeTextShapingContext(
        ReadOnlySpan<byte> fontData,
        uint faceIndex = 0,
        ReadOnlySpan<byte> normalizationData = default)
    {
        nint context = 0;
        fixed (byte* fontPointer = fontData)
        fixed (byte* normalizationPointer = normalizationData)
        {
            NativeRendererStatus status = NativeMethods.CreateTextContext(
                NativeMethods.AbiVersion,
                fontPointer,
                checked((nuint)fontData.Length),
                faceIndex,
                normalizationPointer,
                checked((nuint)normalizationData.Length),
                &context);
            if (status != NativeRendererStatus.Success || context == 0)
            {
                if (context != 0) NativeMethods.DestroyTextContext(context);
                throw new InvalidOperationException(
                    $"Native text context creation failed with {status}.");
            }
        }
        try { _owner = new NativeTextContextOwner(context, NativeMethods.DestroyTextContext); }
        catch
        {
            NativeMethods.DestroyTextContext(context);
            throw;
        }
    }

    /// <summary>
    /// Creates a retained native text context directly over caller-owned
    /// immutable font bytes without copying the font payload. The memory stays
    /// pinned until the last native context, paragraph, or glyph resource
    /// referencing the font is destroyed.
    /// </summary>
    public static NativeTextShapingContext CreateShared(
        ReadOnlyMemory<byte> fontData,
        uint faceIndex = 0,
        ReadOnlySpan<byte> normalizationData = default)
    {
        if (fontData.IsEmpty)
        {
            throw new InvalidOperationException(
                $"Native text context creation failed with {NativeRendererStatus.InvalidArgument}.");
        }

        SharedFontPin pin = new(fontData);
        GCHandle gcHandle = default;
        bool nativeOwnsRelease = false;
        nint context = 0;
        try
        {
            gcHandle = GCHandle.Alloc(pin);
            fixed (byte* normalizationPointer = normalizationData)
            {
                NativeRendererStatus status = NativeMethods.CreateTextContextShared(
                    NativeMethods.AbiVersion,
                    pin.Pointer,
                    checked((nuint)fontData.Length),
                    faceIndex,
                    normalizationPointer,
                    checked((nuint)normalizationData.Length),
                    GCHandle.ToIntPtr(gcHandle),
                    s_releaseSharedFontPinAddress,
                    &context);
                if (status != NativeRendererStatus.Success || context == 0)
                {
                    if (context != 0)
                    {
                        nativeOwnsRelease = true;
                        NativeMethods.DestroyTextContext(context);
                    }
                    throw new InvalidOperationException(
                        $"Native text context creation failed with {status}.");
                }
            }

            nativeOwnsRelease = true;
            return new NativeTextShapingContext(context);
        }
        finally
        {
            if (!nativeOwnsRelease)
            {
                pin.Release();
                if (gcHandle.IsAllocated)
                {
                    gcHandle.Free();
                }
            }
        }
    }

    ~NativeTextShapingContext() => DisposeCore();

    /// <summary>
    /// Copies one immutable fallback face into the retained native context.
    /// The returned index is carried by positioned paragraph glyphs.
    /// </summary>
    public NativeRendererStatus AddFallbackFont(
        ReadOnlySpan<byte> fontData,
        out uint fontIndex,
        uint faceIndex = 0,
        ulong identity = 0)
    {
        using var use = _owner.Acquire();
        nint handle = use.Handle;
        fontIndex = 0;
        fixed (byte* fontPointer = fontData)
        fixed (uint* index = &fontIndex)
        {
            return NativeMethods.AddTextContextFallbackFont(
                handle,
                fontPointer,
                checked((nuint)fontData.Length),
                faceIndex,
                identity,
                index);
        }
    }

    /// <summary>
    /// Registers one immutable fallback face directly over caller-owned font
    /// bytes without copying the payload. The memory stays pinned until the
    /// last native context, paragraph, or glyph resource referencing this face
    /// is destroyed.
    /// </summary>
    public NativeRendererStatus AddSharedFallbackFont(
        ReadOnlyMemory<byte> fontData,
        out uint fontIndex,
        uint faceIndex = 0,
        ulong identity = 0)
    {
        using var use = _owner.Acquire();
        nint handle = use.Handle;
        fontIndex = 0;
        if (fontData.IsEmpty)
        {
            fixed (uint* index = &fontIndex)
            {
                return NativeMethods.AddTextContextSharedFallbackFont(
                    handle,
                    null,
                    0,
                    faceIndex,
                    identity,
                    0,
                    0,
                    index);
            }
        }

        SharedFontPin pin = new(fontData);
        GCHandle gcHandle = default;
        bool nativeOwnsRelease = false;
        try
        {
            gcHandle = GCHandle.Alloc(pin);
            fixed (uint* index = &fontIndex)
            {
                NativeRendererStatus status = NativeMethods.AddTextContextSharedFallbackFont(
                    handle,
                    pin.Pointer,
                    checked((nuint)fontData.Length),
                    faceIndex,
                    identity,
                    GCHandle.ToIntPtr(gcHandle),
                    s_releaseSharedFontPinAddress,
                    index);
                if (status == NativeRendererStatus.Success)
                {
                    nativeOwnsRelease = true;
                }
                return status;
            }
        }
        finally
        {
            if (!nativeOwnsRelease)
            {
                pin.Release();
                if (gcHandle.IsAllocated)
                {
                    gcHandle.Free();
                }
            }
        }
    }

    /// <summary>
    /// Copies exact font-provided hdmx advances in device pixels, without size
    /// substitution or hint execution. Missing records succeed with available
    /// false and leave advances unchanged. Invalid requests do not publish
    /// partial advances; output beyond glyphIndices.Length is always untouched.
    /// Font index zero is the primary face. Spans must not overlap.
    /// </summary>
    public NativeRendererStatus GetDeviceAdvances(
        uint fontIndex, uint pixelsPerEm, ReadOnlySpan<uint> glyphIndices,
        Span<float> advances, out bool available)
    {
        using var use = _owner.Acquire();
        available = false;
        uint nativeAvailable = 0;
        fixed (uint* glyphs = glyphIndices)
        fixed (float* output = advances)
        {
            NativeRendererStatus status = NativeMethods.GetTextContextDeviceAdvances(
                use.Handle, fontIndex, pixelsPerEm, glyphs, checked((uint)glyphIndices.Length),
                output, checked((uint)advances.Length), &nativeAvailable);
            available = status == NativeRendererStatus.Success && nativeAvailable == 1;
            return status;
        }
    }

    public NativeRendererStatus GetRequirements(
        in NativeTextShapeInput input,
        out NativeTextShapeRequirements requirements)
    {
        using var use = _owner.Acquire();
        nint handle = use.Handle;
        requirements = new NativeTextShapeRequirements
        {
            StructSize = (uint)Unsafe.SizeOf<NativeTextShapeRequirements>()
        };
        fixed (NativeTextScalar* scalars = input.Input)
        fixed (NativeTextScalar* preContext = input.PreContext)
        fixed (NativeTextScalar* postContext = input.PostContext)
        fixed (NativeTextFeature* features = input.Features)
        fixed (short* coordinates = input.NormalizedCoordinates)
        {
            NativeTextShapeRequest request = NativeTextShapingInterop.CreateRequest(
                in input,
                null,
                scalars,
                preContext,
                postContext,
                features,
                coordinates,
                null,
                includeOwnedResources: false);
            fixed (NativeTextShapeRequirements* requirementsPtr = &requirements)
            {
                return NativeMethods.GetTextContextShapeRequirements(
                    handle,
                    &request,
                    requirementsPtr);
            }
        }
    }

    public NativeRendererStatus Shape(
        in NativeTextShapeInput input,
        Span<NativeTextShapingGlyph> glyphs,
        Span<byte> scratch,
        out NativeTextShapeResult result)
    {
        using var use = _owner.Acquire();
        nint handle = use.Handle;
        result = new NativeTextShapeResult
        {
            StructSize = (uint)Unsafe.SizeOf<NativeTextShapeResult>()
        };
        fixed (NativeTextScalar* scalars = input.Input)
        fixed (NativeTextScalar* preContext = input.PreContext)
        fixed (NativeTextScalar* postContext = input.PostContext)
        fixed (NativeTextFeature* features = input.Features)
        fixed (short* coordinates = input.NormalizedCoordinates)
        fixed (NativeTextShapingGlyph* glyphOutput = glyphs)
        fixed (byte* scratchData = scratch)
        fixed (NativeTextShapeResult* resultPtr = &result)
        {
            NativeTextShapeRequest request = NativeTextShapingInterop.CreateRequest(
                in input,
                null,
                scalars,
                preContext,
                postContext,
                features,
                coordinates,
                null,
                includeOwnedResources: false);
            return NativeMethods.ShapeTextContext(
                handle,
                &request,
                glyphOutput,
                checked((uint)glyphs.Length),
                scratchData,
                checked((nuint)scratch.Length),
                resultPtr);
        }
    }

    public NativeRendererStatus GetParagraphRequirements(
        in NativeTextShapeInput input,
        in NativeTextParagraphOptions options,
        out NativeTextParagraphRequirements requirements)
    {
        using var use = _owner.Acquire();
        nint handle = use.Handle;
        requirements = new NativeTextParagraphRequirements
        {
            StructSize = (uint)Unsafe.SizeOf<NativeTextParagraphRequirements>()
        };
        fixed (NativeTextScalar* scalars = input.Input)
        fixed (NativeTextScalar* preContext = input.PreContext)
        fixed (NativeTextScalar* postContext = input.PostContext)
        fixed (NativeTextFeature* features = input.Features)
        fixed (short* coordinates = input.NormalizedCoordinates)
        fixed (NativeTextParagraphRequirements* requirementsPtr = &requirements)
        {
            NativeTextShapeRequest shaping = NativeTextShapingInterop.CreateRequest(
                in input,
                null,
                scalars,
                preContext,
                postContext,
                features,
                coordinates,
                null,
                includeOwnedResources: false);
            NativeTextLayoutOptions layout = CreateParagraphLayoutOptions(
                in input, in options);
            return NativeMethods.GetTextContextParagraphRequirements(
                handle,
                &shaping,
                &layout,
                requirementsPtr);
        }
    }

    public NativeRendererStatus LayoutParagraph(
        in NativeTextShapeInput input,
        in NativeTextParagraphOptions options,
        Span<NativePositionedTextGlyph> glyphs,
        Span<NativePositionedTextLine> lines,
        Span<byte> scratch,
        out NativeTextParagraphResult result)
    {
        using var use = _owner.Acquire();
        nint handle = use.Handle;
        result = new NativeTextParagraphResult
        {
            StructSize = (uint)Unsafe.SizeOf<NativeTextParagraphResult>()
        };
        fixed (NativeTextScalar* scalars = input.Input)
        fixed (NativeTextScalar* preContext = input.PreContext)
        fixed (NativeTextScalar* postContext = input.PostContext)
        fixed (NativeTextFeature* features = input.Features)
        fixed (short* coordinates = input.NormalizedCoordinates)
        fixed (NativePositionedTextGlyph* positioned = glyphs)
        fixed (NativePositionedTextLine* positionedLines = lines)
        fixed (byte* scratchData = scratch)
        fixed (NativeTextParagraphResult* resultPtr = &result)
        {
            NativeTextShapeRequest shaping = NativeTextShapingInterop.CreateRequest(
                in input,
                null,
                scalars,
                preContext,
                postContext,
                features,
                coordinates,
                null,
                includeOwnedResources: false);
            NativeTextLayoutOptions layout = CreateParagraphLayoutOptions(
                in input, in options);
            return NativeMethods.LayoutTextContextParagraph(
                handle,
                &shaping,
                &layout,
                positioned,
                checked((uint)glyphs.Length),
                positionedLines,
                checked((uint)lines.Length),
                scratchData,
                checked((nuint)scratch.Length),
                resultPtr);
        }
    }

    public void Dispose()
    {
        DisposeCore();
        GC.SuppressFinalize(this);
    }

    private static NativeTextLayoutOptions CreateParagraphLayoutOptions(
        in NativeTextShapeInput input,
        in NativeTextParagraphOptions options) => new()
    {
        StructSize = (uint)Unsafe.SizeOf<NativeTextLayoutOptions>(),
        Scale = options.Scale,
        MaximumWidth = options.MaximumWidth,
        LineHeight = options.LineHeight,
        MaximumLines = options.MaximumLines,
        Direction = (uint)input.Direction,
        Trimming = (uint)options.Trimming,
        Alignment = (uint)options.Alignment,
        EllipsisGlyphId = options.EllipsisGlyphId,
        EllipsisAdvance = options.EllipsisAdvance
    };

    private void DisposeCore()
    {
        // Null is possible when the native constructor or owner allocation failed.
        _owner?.Dispose();
    }
}

public partial struct NativeTextScalar
{
    public NativeTextScalar(uint codePoint, uint inputIndex, ushort inputLength)
    {
        CodePoint = codePoint;
        InputIndex = inputIndex;
        InputLength = inputLength;
        CanonicalCombiningClass = 0;
        Reserved = 0;
        Script = 0;
    }
}

public partial struct NativeTextFeature
{
    public NativeTextFeature(uint tag, uint value = 1, uint start = 0, uint end = uint.MaxValue)
    {
        Tag = tag;
        Value = value;
        Start = start;
        End = end;
    }
}

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend.Native;

internal static unsafe partial class NativeMethods
{
    internal const string LibraryName = "progpu_native";
    internal const uint AbiVersion = 5;
    internal const uint WgpuNativeMay2024BackendAbi = 1;
    internal const uint DawnWebScene2026JulyBackendAbi = 2;
    internal const uint BrowserWebGpu2025OctoberBackendAbi = 3;
    internal const uint D3d12Native2026DecemberBackendAbi = 4;
    internal const uint VulkanInterop2026DecemberBackendAbi = 5;
    internal const uint MetalInterop2026DecemberBackendAbi = 6;
    internal const uint CustomPartnerSpi2026DecemberBackendAbi = 7;
    internal const uint GeometryFrameCapturePayloadHash = 1U;
    internal const uint GeometryFrameRetainCompiledPayload = 1U << 1;
    internal const uint PathFrameStagedSignedWinding = 1U << 2;
    internal const uint ClipChainStagedSignedWinding = 1U;
    internal const uint SceneStreamMagic = 0x31534750U;
    internal const uint SceneStreamVersion = 1U;
    internal const uint SceneStreamEndianMarker = 0x01020304U;
    internal const uint SceneMaximumStackDepth = 64U;
    internal const uint SceneMaximumStreamBytes = 256U * 1024U * 1024U;
    internal const uint SceneMaximumCommands = 1024U * 1024U;
    internal const uint SceneMaximumResources = 256U * 1024U;
    internal const uint SceneMaximumMaterializedLayers = 16U;
    internal const uint SceneMaximumLayerBytes = 256U * 1024U * 1024U;
    internal const uint SceneMaximumBrushes = 1024U * 1024U;
    internal const uint SceneMaximumGradientStops = 64U * 1024U;
    internal const uint SceneMaximumGuidelinesPerAxis = 65535U;
    internal const uint SceneMaximumDrawBrushIndices = 1024U * 1024U;
    internal const uint SceneMaximumTextStyles = 1024U * 1024U;
    internal const uint SceneNoIndex = uint.MaxValue;
    internal const uint SceneMetricsSnapshotReused = 1U;

    [StructLayout(LayoutKind.Sequential)]
    internal struct DrawState
    {
        internal uint StructSize;
        internal uint Flags;
        internal float Opacity;
        internal uint Reserved;
        internal NativeImageRect ClipRect;
        internal float GroupOpacity;
        internal uint GroupRevision;
        internal nuint GroupMask;
        internal nuint GroupEffect;
        internal nuint GroupEffectChain;
        internal GpuBlendMode GroupBlendMode;
        internal uint Reserved2;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GroupEffect
    {
        internal uint StructSize;
        internal NativeGroupEffectKind Kind;
        internal uint Flags;
        internal uint Revision;
        internal float SigmaX;
        internal float SigmaY;
        internal uint Reserved;
        internal uint Reserved2;
        internal float OffsetX;
        internal float OffsetY;
        internal float ColorR;
        internal float ColorG;
        internal float ColorB;
        internal float ColorA;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GroupEffectChain
    {
        internal uint StructSize;
        internal uint EffectCount;
        internal uint Revision;
        internal uint Reserved;
        internal GroupEffect* Effects;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GroupMask
    {
        internal uint StructSize;
        internal NativeGroupMaskKind Kind;
        internal uint Flags;
        internal uint Reserved;
        internal nuint ExternalView;
        internal uint Width;
        internal uint Height;
        internal NativeImageSampling Sampling;
        internal NativeMaskTextureFormat TextureFormat;
        internal uint Revision;
        internal uint Reserved2;
        internal NativeImageRect DestinationRect;
        internal NativeImageRect Bounds;
        internal Matrix3x2 Transform;
        internal Vector4 CornerRadiiX;
        internal Vector4 CornerRadiiY;
        internal float Opacity;
        internal uint Reserved3;
        internal ClipChain* ClipChain;
    }

    internal partial struct SceneCommand
    {
        internal NativeImageRect Bounds
        {
            readonly get => new(BoundsX, BoundsY, BoundsWidth, BoundsHeight);
            set
            {
                BoundsX = value.X;
                BoundsY = value.Y;
                BoundsWidth = value.Width;
                BoundsHeight = value.Height;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneBand
    {
        internal uint StructSize;
        internal uint Flags;
        internal uint Y0;
        internal uint Y1;
        internal void* Stream;
        internal nuint StreamSize;
        internal ulong SceneId;
        internal ulong Generation;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ClipChain
    {
        internal uint StructSize;
        internal uint Flags;
        internal NativeClipPath* Paths;
        internal nuint PathCount;
        internal NativePathSegment* Segments;
        internal nuint SegmentCount;
        internal NativePathBooleanNode* BooleanNodes;
        internal nuint BooleanNodeCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Frame
    {
        internal uint StructSize;
        internal uint Width;
        internal uint Height;
        internal float DpiScale;
        internal nuint TargetView;
        internal NativeColor ClearColor;
        internal NativeSolidRectangle* Rectangles;
        internal nuint RectangleCount;
        internal DrawState* DrawState;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FrameMetrics
    {
        internal uint StructSize;
        internal uint DrawCallCount;
        internal uint VertexCount;
        internal uint Reserved;
        internal ulong VertexUploadBytes;
        internal ulong UniformUploadBytes;
        internal ulong SubmissionCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AnalyticFrame
    {
        internal uint StructSize;
        internal uint Width;
        internal uint Height;
        internal float DpiScale;
        internal nuint TargetView;
        internal NativeColor ClearColor;
        internal NativeAnalyticPrimitive* Primitives;
        internal nuint PrimitiveCount;
        internal DrawState* DrawState;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AnalyticFrameMetrics
    {
        internal uint StructSize;
        internal uint DrawCallCount;
        internal uint VertexCount;
        internal uint IndexCount;
        internal ulong VertexUploadBytes;
        internal ulong IndexUploadBytes;
        internal ulong UniformUploadBytes;
        internal ulong SubmissionCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GeometryFrame
    {
        internal uint StructSize;
        internal uint Width;
        internal uint Height;
        internal float DpiScale;
        internal nuint TargetView;
        internal NativeColor ClearColor;
        internal NativeGeometryPrimitive* Primitives;
        internal nuint PrimitiveCount;
        internal uint Flags;
        internal uint Reserved;
        internal Vector2* Points;
        internal nuint PointCount;
        internal NativePolyline* Polylines;
        internal nuint PolylineCount;
        internal double* Doubles;
        internal nuint DoubleCount;
        internal NativeDashStyle* DashStyles;
        internal nuint DashStyleCount;
        internal NativeSpline* Splines;
        internal nuint SplineCount;
        internal DrawState* DrawState;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GeometryFrameMetrics
    {
        internal uint StructSize;
        internal uint DrawCallCount;
        internal uint VertexCount;
        internal uint IndexCount;
        internal ulong VertexUploadBytes;
        internal ulong IndexUploadBytes;
        internal ulong BrushUploadBytes;
        internal ulong UniformUploadBytes;
        internal ulong SubmissionCount;
        internal ulong PayloadHash;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PathFrame
    {
        internal uint StructSize;
        internal uint Width;
        internal uint Height;
        internal float DpiScale;
        internal nuint TargetView;
        internal NativeColor ClearColor;
        internal NativePathFill* Paths;
        internal nuint PathCount;
        internal NativePathSegment* Segments;
        internal nuint SegmentCount;
        internal uint Flags;
        internal uint ContentRevision;
        internal DrawState* DrawState;
        internal NativePathBooleanNode* BooleanNodes;
        internal nuint BooleanNodeCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PathFrameMetrics
    {
        internal uint StructSize;
        internal uint DrawCallCount;
        internal uint VertexCount;
        internal uint IndexCount;
        internal uint RasterizedPathCount;
        internal uint AtlasWidth;
        internal uint AtlasHeight;
        internal uint AtlasGeneration;
        internal ulong VertexUploadBytes;
        internal ulong IndexUploadBytes;
        internal ulong BrushUploadBytes;
        internal ulong PathUploadBytes;
        internal ulong CoverageStagingBytes;
        internal ulong UniformUploadBytes;
        internal ulong SubmissionCount;
        internal ulong PayloadHash;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GlyphFrame
    {
        internal uint StructSize;
        internal uint Width;
        internal uint Height;
        internal float DpiScale;
        internal nuint TargetView;
        internal NativeColor ClearColor;
        internal NativeGlyphOutline* Outlines;
        internal nuint OutlineCount;
        internal NativePathSegment* Segments;
        internal nuint SegmentCount;
        internal NativePositionedGlyph* Glyphs;
        internal nuint GlyphCount;
        internal uint Flags;
        internal uint ContentRevision;
        internal DrawState* DrawState;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GlyphFrameMetrics
    {
        internal uint StructSize;
        internal uint DrawCallCount;
        internal uint GlyphCount;
        internal uint RasterizedGlyphCount;
        internal uint AtlasWidth;
        internal uint AtlasHeight;
        internal uint AtlasGeneration;
        internal uint AtlasGrowthCount;
        internal ulong InstanceUploadBytes;
        internal ulong OutlineUploadBytes;
        internal ulong CoverageStagingBytes;
        internal ulong UniformUploadBytes;
        internal ulong SubmissionCount;
        internal ulong PayloadHash;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ImageFrame
    {
        internal uint StructSize;
        internal uint Width;
        internal uint Height;
        internal float DpiScale;
        internal nuint TargetView;
        internal NativeColor ClearColor;
        internal byte* RgbaPixels;
        internal nuint PixelBytes;
        internal uint ImageWidth;
        internal uint ImageHeight;
        internal uint RowBytes;
        internal NativeImageSampling Sampling;
        internal uint ImageRevision;
        internal uint ContentRevision;
        internal NativeImageRect SourceRect;
        internal NativeImageRect DestinationRect;
        internal Matrix3x2 Transform;
        internal float Opacity;
        internal uint Reserved;
        internal nuint ExternalSourceView;
        internal uint SourceFlags;
        internal uint Reserved2;
        internal nuint ExternalMaskView;
        internal uint MaskWidth;
        internal uint MaskHeight;
        internal NativeImageRect MaskDestinationRect;
        internal uint MaskRevision;
        internal NativeImageSampling MaskSampling;
        internal DrawState* DrawState;
        internal float CubicB;
        internal float CubicC;
        internal uint MaxAnisotropy;
        internal uint Reserved3;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ImageFrameMetrics
    {
        internal uint StructSize;
        internal uint DrawCallCount;
        internal uint VertexCount;
        internal uint IndexCount;
        internal uint TextureGeneration;
        internal uint Reserved;
        internal ulong VertexUploadBytes;
        internal ulong IndexUploadBytes;
        internal ulong TextureUploadBytes;
        internal ulong UniformUploadBytes;
        internal ulong SubmissionCount;
        internal ulong PayloadHash;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LayerMetrics
    {
        internal uint StructSize;
        internal uint TextureWidth;
        internal uint TextureHeight;
        internal uint TextureGeneration;
        internal uint AllocationCount;
        internal uint ContentPassCount;
        internal uint CompositePassCount;
        internal uint CacheHit;
        internal ulong TextureBytes;
        internal ulong VertexUploadBytes;
        internal ulong UniformUploadBytes;
        internal NativeGroupMaskKind MaskKind;
        internal uint MaskRevision;
        internal uint MaskBindGroupGeneration;
        internal uint MaskBindGroupCacheHit;
        internal ulong MaskUniformUploadBytes;
        internal uint ClipPathCount;
        internal uint ClipRasterizedPathCount;
        internal uint ClipPassCount;
        internal uint ClipCacheHit;
        internal ulong ClipPathUploadBytes;
        internal ulong ClipCoverageStagingBytes;
        internal ulong ClipTextureBytes;
        internal NativeGroupEffectKind EffectKind;
        internal uint EffectRevision;
        internal uint EffectPassCount;
        internal uint EffectCacheHit;
        internal ulong EffectUniformUploadBytes;
        internal ulong EffectTextureBytes;
        internal uint EffectCount;
        internal uint EffectChainRevision;
        internal uint EffectTextureGeneration;
        internal uint EffectAllocationCount;
        internal GpuBlendMode BlendMode;
        internal uint BlendSourcePassCount;
        internal uint BlendPipelineCacheHit;
        internal uint BlendSourceTextureGeneration;
        internal uint BlendSourceAllocationCount;
        internal uint Reserved;
        internal ulong BlendSourceTextureBytes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    internal unsafe struct EngineInfo
    {
        internal uint StructSize;
        internal uint AbiVersion;
        internal uint BackendAbi;
        internal uint Reserved;
        internal ulong Capabilities;
        internal fixed byte Name[64];
    }

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_get_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint GetAbiVersion();

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_get_info")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte GetInfo(EngineInfo* info);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_scene_validate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ValidateScene(
        void* stream,
        nuint streamSize,
        SceneMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Create(
        EngineOptions* options,
        nint* engine);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_mark_device_lost")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus MarkDeviceLost(nint engine);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_recreate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Recreate(
        nint source,
        EngineOptions* options,
        nint* replacement);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void Destroy(nint engine);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_update_scene")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus UpdateScene(
        nint engine,
        void* stream,
        nuint streamSize,
        SceneMetrics* metrics);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_bind_scene_external_images")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus BindSceneExternalImages(
        nint engine,
        SceneExternalImageBinding* bindings,
        nuint bindingCount);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_render_scene")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderScene(
        nint engine,
        SceneFrame* frame,
        SceneFrameMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_begin_hit_test")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus BeginHitTest(
        nint engine,
        NativeGpuHitTestQuery* query,
        ulong* requestToken);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_poll_hit_test")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus PollHitTest(
        nint engine,
        ulong requestToken,
        NativeGpuHitTestResult* results,
        uint resultCapacity,
        uint* resultCount,
        NativeGpuHitTestResult* summary,
        byte* complete);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_wait_hit_test")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus WaitHitTest(
        nint engine,
        ulong requestToken,
        NativeGpuHitTestResult* results,
        uint resultCapacity,
        uint* resultCount,
        NativeGpuHitTestResult* summary);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_hit_test_index")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetHitTestIndex(
        nint engine, NativeSceneHitTestIndex* index, byte* hasIndex, byte* uploaded);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_render")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Render(
        nint engine,
        Frame* frame,
        FrameMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_render_analytic")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderAnalytic(
        nint engine,
        AnalyticFrame* frame,
        AnalyticFrameMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_render_geometry")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderGeometry(
        nint engine,
        GeometryFrame* frame,
        GeometryFrameMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_render_paths")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderPaths(
        nint engine,
        PathFrame* frame,
        PathFrameMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_render_glyphs")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderGlyphs(
        nint engine,
        GlyphFrame* frame,
        GlyphFrameMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_render_image")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderImage(
        nint engine,
        ImageFrame* frame,
        ImageFrameMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_last_submission")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetLastSubmission(
        nint engine,
        ulong* submissionIndex);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_layer_metrics")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetLayerMetrics(
        nint engine,
        LayerMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_gpu_memory_snapshot")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetGpuMemorySnapshot(nint engine, NativeGpuMemorySnapshot* snapshot);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_cache_raster_limits")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetCacheRasterLimits(nint engine, NativeCacheRasterLimits* limits);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_poll_submission")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus PollSubmission(
        nint engine,
        ulong submissionIndex,
        byte wait,
        byte* complete);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_last_error")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nuint GetLastError(
        nint engine,
        byte* destination,
        nuint destinationSize);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_get_shape_requirements")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetTextShapeRequirements(
        NativeTextShapeRequest* request,
        NativeTextShapeRequirements* requirements);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_resolve_language_tag")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ResolveTextLanguageTag(
        byte* languageUtf8,
        nuint languageSize,
        uint* languageTag);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_resolve_digit_context")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ResolveTextDigitContext(
        char* text, uint textLength, byte initialArabicContext,
        byte* substitutionContext, uint contextCapacity, byte* finalArabicContext);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_resolve_digit_context_with_graphemes")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ResolveTextDigitContextWithGraphemes(
        char* text, uint textLength, byte initialArabicContext,
        byte* substitutionContext, uint contextCapacity,
        byte* graphemeStarts, uint graphemeCapacity, byte* finalArabicContext);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus CreateTextContext(
        uint abiVersion,
        byte* fontData,
        nuint fontSize,
        uint faceIndex,
        byte* normalizationData,
        nuint normalizationDataSize,
        nint* context);

    // Mono's WebAssembly interpreter rejects function-pointer parameters on
    // native imports, so pass the release callback as a raw nint address.
    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_create_shared")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus CreateTextContextShared(
        uint abiVersion,
        byte* fontData,
        nuint fontSize,
        uint faceIndex,
        byte* normalizationData,
        nuint normalizationDataSize,
        nint fontOwner,
        nint release,
        nint* context);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_get_device_advances")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetTextContextDeviceAdvances(
        nint context, uint fontIndex, uint pixelsPerEm, uint* glyphIndices,
        uint glyphCount, float* advances, uint advanceCapacity, uint* available);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DestroyTextContext(nint context);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_context_add_fallback_font")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus AddTextContextFallbackFont(
        nint context,
        byte* fontData,
        nuint fontSize,
        uint faceIndex,
        ulong identity,
        uint* fontIndex);

    // Pass release as an address (nint) for Mono WebAssembly interpreter compatibility.
    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_context_add_shared_fallback_font")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus AddTextContextSharedFallbackFont(
        nint context,
        byte* fontData,
        nuint fontSize,
        uint faceIndex,
        ulong identity,
        nint fontOwner,
        nint release,
        uint* fontIndex);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_context_get_shape_requirements")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetTextContextShapeRequirements(
        nint context,
        NativeTextShapeRequest* request,
        NativeTextShapeRequirements* requirements);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_shape")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ShapeTextContext(
        nint context,
        NativeTextShapeRequest* request,
        NativeTextShapingGlyph* glyphs,
        uint glyphCapacity,
        byte* scratch,
        nuint scratchSize,
        NativeTextShapeResult* result);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_shape")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ShapeText(
        NativeTextShapeRequest* request,
        NativeTextShapingGlyph* glyphs,
        uint glyphCapacity,
        byte* scratch,
        nuint scratchSize,
        NativeTextShapeResult* result);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_layout_get_requirements")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetTextLayoutRequirements(
        NativeTextLayoutRequest* request,
        NativeTextLayoutRequirements* requirements);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_layout")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus LayoutText(
        NativeTextLayoutRequest* request,
        NativePositionedTextGlyph* glyphs,
        uint glyphCapacity,
        NativePositionedTextLine* lines,
        uint lineCapacity,
        byte* scratch,
        nuint scratchSize,
        NativeTextLayoutResult* result);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_vertical_layout_get_requirements")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetTextVerticalLayoutRequirements(
        NativeTextLayoutRequest* request,
        NativeTextVerticalLayoutRequirements* requirements);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_vertical_layout")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus LayoutTextVertical(
        NativeTextLayoutRequest* request,
        NativePositionedTextGlyph* glyphs,
        uint glyphCapacity,
        NativePositionedTextColumn* columns,
        uint columnCapacity,
        byte* scratch,
        nuint scratchSize,
        NativeTextVerticalLayoutResult* result);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_get_line_break_requirements")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetTextLineBreakRequirements(
        NativeTextScalar* input,
        uint inputCount,
        NativeTextLineBreakRequirements* requirements);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_resolve_line_breaks")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ResolveTextLineBreaks(
        NativeTextScalar* input,
        uint inputCount,
        NativeTextLineBreakKind* breaksAfter,
        uint breakCapacity,
        byte* scratch,
        nuint scratchSize,
        NativeTextLineBreakResult* result);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_get_bidi_requirements")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetTextBidiRequirements(
        NativeTextScalar* input,
        uint inputCount,
        NativeTextBidiRequirements* requirements);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_resolve_bidi")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ResolveTextBidi(
        NativeTextScalar* input,
        uint inputCount,
        int requestedParagraphLevel,
        NativeTextBidiLevel* levels,
        uint levelCapacity,
        byte* scratch,
        nuint scratchSize,
        NativeTextBidiResult* result);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_resolve_styled_bidi")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ResolveStyledTextBidi(
        NativeTextScalar* input, uint inputCount, int requestedParagraphLevel,
        NativeTextStyleRun* styles, uint styleCount,
        NativeTextBidiLevel* levels, uint levelCapacity,
        byte* scratch, nuint scratchSize, NativeTextBidiResult* result);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_context_get_paragraph_requirements")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetTextContextParagraphRequirements(
        nint context,
        NativeTextShapeRequest* shaping,
        NativeTextLayoutOptions* layout,
        NativeTextParagraphRequirements* requirements);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_text_context_layout_paragraph")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus LayoutTextContextParagraph(
        nint context,
        NativeTextShapeRequest* shaping,
        NativeTextLayoutOptions* layout,
        NativePositionedTextGlyph* glyphs,
        uint glyphCapacity,
        NativePositionedTextLine* lines,
        uint lineCapacity,
        byte* scratch,
        nuint scratchSize,
        NativeTextParagraphResult* result);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_adopt_owner_thread")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus AdoptOwnerThread(nint engine);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_update_scene_delta")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus UpdateSceneDelta(
        nint engine,
        NativeSceneDelta* delta,
        SceneMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_set_scene_budget")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus SetSceneBudget(nint engine, ulong bytes);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_release_scene")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ReleaseScene(nint engine, ulong sceneId);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_scene_store_metrics")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetSceneStoreMetrics(
        nint engine,
        NativeSceneStoreMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_take_upload_counters")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus TakeUploadCounters(
        nint engine,
        NativeUploadCounters* counters);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_register_glyph_outlines")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RegisterGlyphOutlines(
        nint engine,
        NativeRegisteredGlyphOutline* outlines,
        nuint outlineCount,
        NativePathSegment* segments,
        nuint segmentCount);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_release_glyph_face")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ReleaseGlyphFace(nint engine, ulong faceId);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_render_scene_borrowed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderSceneBorrowed(
        nint engine,
        SceneFrame* frame,
        void* stream,
        nuint streamSize,
        SceneMetrics* sceneMetrics,
        SceneFrameMetrics* frameMetrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_render_scene_bands_borrowed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderSceneBandsBorrowed(
        nint engine,
        SceneFrame* frame,
        SceneBand* bands,
        nuint bandCount,
        SceneMetrics* sceneMetrics,
        SceneFrameMetrics* frameMetrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_submit_scene_stream")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus SubmitSceneStream(
        nint engine,
        SceneFrame* frame,
        void* stream,
        nuint streamSize,
        SceneMetrics* sceneMetrics,
        SceneFrameMetrics* frameMetrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_trim_memory")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus TrimMemory(nint engine);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_set_present_copy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus SetPresentCopy(
        nint engine,
        nuint sourceTexture,
        nuint destinationTexture);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_memory_census")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetMemoryCensus(
        nint engine,
        NativeMemoryCensus* census);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_read_frame_counters")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ReadFrameCounters(
        nint engine,
        NativeFrameCounters* counters);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_write_pipeline_record")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus WritePipelineRecord(
        nint engine,
        void* buffer,
        nuint capacity,
        nuint* written);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_read_pipeline_record")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ReadPipelineRecord(
        nint engine,
        void* bytes,
        nuint length);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_pipeline_record_info")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetPipelineRecordInfo(
        nint engine,
        NativePipelineRecordInfo* info);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_prewarm")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Prewarm(nint engine);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_prewarm_status")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetPrewarmStatus(
        nint engine,
        NativePrewarmStatus* status);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_wait_prewarm")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus WaitPrewarm(nint engine);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_set_memory_budget")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus SetMemoryBudget(
        nint engine,
        MemoryBudgetOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_memory_budget")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetMemoryBudget(
        nint engine,
        MemoryBudgetOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_trim_for_suspend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus TrimForSuspend(
        nint engine,
        ulong* freedBytes);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_set_zero_alloc_mode")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus SetZeroAllocMode(
        nint engine,
        byte enabled,
        ulong ringCapacityBytes);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_frame_alloc_stats")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetFrameAllocStats(
        nint engine,
        FrameAllocStats* stats);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_get_adapter_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint GetDx12AdapterAbiVersion();

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_load_cooked_shader_pack")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Dx12LoadCookedShaderPack(
        nint engine,
        void* packBytes,
        nuint packSize,
        uint* loadedShaderCount);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_enumerate_closed_pso_set")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Dx12EnumerateClosedPsoSet(
        nint engine,
        uint targetFormat,
        NativeSodbEntry* entries,
        nuint entryCapacity,
        nuint* totalCount);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_export_sodb")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Dx12ExportSodb(
        nint engine,
        uint targetFormat,
        void* buffer,
        nuint capacity,
        nuint* written,
        NativeSodbSummary* summary);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_export_pipeline_library")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Dx12ExportPipelineLibrary(
        nint engine,
        void* buffer,
        nuint capacity,
        nuint* written);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_import_pipeline_library")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Dx12ImportPipelineLibrary(
        nint engine,
        void* bytes,
        nuint byteSize,
        uint* importedPsoCount);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_get_asd_stats")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Dx12GetAsdStats(
        nint engine,
        NativeAsdStats* stats);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_set_hdr_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus SetHdrOptions(
        nint engine,
        HdrOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_hdr_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetHdrOptions(
        nint engine,
        HdrOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_set_upscale_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus SetUpscaleOptions(
        nint engine,
        UpscaleOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_upscale_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetUpscaleOptions(
        nint engine,
        UpscaleOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_set_color_vision_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus SetColorVisionOptions(
        nint engine,
        ColorVisionOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_color_vision_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetColorVisionOptions(
        nint engine,
        ColorVisionOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_set_hdr_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Dx12SetHdrOptions(
        nint engine,
        HdrOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_set_upscale_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Dx12SetUpscaleOptions(
        nint engine,
        UpscaleOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_set_color_vision_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Dx12SetColorVisionOptions(
        nint engine,
        ColorVisionOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_should_skip_hudless_frame")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte Dx12ShouldSkipHudlessFrame(
        nint engine,
        ulong hudLayerGeneration);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_import_shared_video_surface")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Dx12ImportSharedVideoSurface(
        nint engine,
        VideoSurfaceDesc* video);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_dx12_unbind_video_surface")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Dx12UnbindVideoSurface(
        nint engine,
        ulong resourceId);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_vk_import_external_video_surface")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus VkImportExternalVideoSurface(
        nint engine,
        VideoSurfaceDesc* video);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_mtl_import_iosurface_video")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus MtlImportIosurfaceVideo(
        nint engine,
        VideoSurfaceDesc* video);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_rhi_interop_get_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint GetRhiInteropAbiVersion();

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_set_frame_capture_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus SetFrameCaptureOptions(
        nint engine,
        FrameCaptureOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_frame_capture_summary")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetFrameCaptureSummary(
        nint engine,
        FrameCaptureSummary* summary);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_export_frame_capture")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ExportFrameCapture(
        nint engine,
        byte* destination,
        nuint destinationCapacity,
        nuint* writtenBytes);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_verify_frame_capture_replay")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus VerifyFrameCaptureReplay(
        nint engine,
        byte* baselinePgfc,
        nuint baselinePgfcSize,
        uint requireFormalAttestation,
        uint* outGateFlags,
        uint* outBudgetViolations);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_replay_frame_capture")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ReplayFrameCapture(
        nint engine,
        SceneFrame* frame,
        byte* baselinePgfc,
        nuint baselinePgfcSize,
        uint requireFormalAttestation,
        uint* outGateFlags,
        uint* outBudgetViolations,
        FrameCaptureSummary* outReplaySummary);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_export_frame_capture_chrome_trace")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ExportFrameCaptureChromeTrace(
        nint engine,
        byte* destination,
        nuint destinationCapacity,
        nuint* writtenBytes);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_export_frame_capture_overdraw_rgba8")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ExportFrameCaptureOverdrawRgba8(
        nint engine,
        byte* destination,
        nuint destinationCapacity,
        uint* outWidth,
        uint* outHeight,
        nuint* writtenBytes);
}

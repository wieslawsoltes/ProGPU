using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend.Native;

internal static unsafe partial class NativeDawnMethods
{
    internal const string LibraryName = "progpu_native_dawn";
    internal const uint AdapterAbiVersion = 1;
    internal const uint RequiredProviderAbiVersion = 2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct EngineOptions
    {
        internal uint StructSize;
        internal uint NativeAbiVersion;
        internal uint AdapterAbiVersion;
        internal uint ProviderAbiVersion;
        internal NativeRendererTextureFormat TargetFormat;
        internal uint Reserved;
        internal nint ResolverContext;
        internal nint ResolveProc;
        internal nuint Instance;
        internal nuint Device;
        internal nuint Queue;
        internal ulong Flags;
    }

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_get_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint GetNativeAbiVersion();

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_get_info")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte GetInfo(NativeMethods.EngineInfo* info);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_dawn_get_adapter_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint GetAdapterAbiVersion();

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_scene_validate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus ValidateScene(
        void* stream,
        nuint streamSize,
        NativeMethods.SceneMetrics* metrics);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_dawn_engine_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Create(
        EngineOptions* options,
        nint* engine);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_mark_device_lost")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus MarkDeviceLost(nint engine);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_dawn_engine_recreate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Recreate(
        nint source,
        EngineOptions* options,
        nint* replacement);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void Destroy(nint engine);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_update_scene")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus UpdateScene(
        nint engine,
        void* stream,
        nuint streamSize,
        NativeMethods.SceneMetrics* metrics);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_bind_scene_external_images")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus BindSceneExternalImages(
        nint engine,
        NativeMethods.SceneExternalImageBinding* bindings,
        nuint bindingCount);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_render_scene")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderScene(
        nint engine,
        NativeMethods.SceneFrame* frame,
        NativeMethods.SceneFrameMetrics* metrics);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_begin_hit_test")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus BeginHitTest(
        nint engine,
        NativeGpuHitTestQuery* query,
        ulong* requestToken);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_poll_hit_test")]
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

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_render")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus Render(
        nint engine,
        NativeMethods.Frame* frame,
        NativeMethods.FrameMetrics* metrics);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_render_analytic")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderAnalytic(
        nint engine,
        NativeMethods.AnalyticFrame* frame,
        NativeMethods.AnalyticFrameMetrics* metrics);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_render_geometry")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderGeometry(
        nint engine,
        NativeMethods.GeometryFrame* frame,
        NativeMethods.GeometryFrameMetrics* metrics);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_render_paths")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderPaths(
        nint engine,
        NativeMethods.PathFrame* frame,
        NativeMethods.PathFrameMetrics* metrics);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_render_glyphs")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderGlyphs(
        nint engine,
        NativeMethods.GlyphFrame* frame,
        NativeMethods.GlyphFrameMetrics* metrics);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_render_image")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderImage(
        nint engine,
        NativeMethods.ImageFrame* frame,
        NativeMethods.ImageFrameMetrics* metrics);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_get_last_submission")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetLastSubmission(
        nint engine,
        ulong* submissionIndex);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_get_layer_metrics")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetLayerMetrics(
        nint engine,
        NativeMethods.LayerMetrics* metrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_gpu_memory_snapshot")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetGpuMemorySnapshot(nint engine, NativeGpuMemorySnapshot* snapshot);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_cache_raster_limits")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetCacheRasterLimits(nint engine, NativeCacheRasterLimits* limits);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_poll_submission")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus PollSubmission(
        nint engine,
        ulong submissionIndex,
        byte wait,
        byte* complete);

    [LibraryImport(
        LibraryName,
        EntryPoint = "progpu_native_engine_get_last_error")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nuint GetLastError(
        nint engine,
        byte* destination,
        nuint destinationSize);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_adopt_owner_thread")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus AdoptOwnerThread(nint engine);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_update_scene_delta")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus UpdateSceneDelta(
        nint engine,
        NativeSceneDelta* delta,
        NativeMethods.SceneMetrics* metrics);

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
        NativeMethods.SceneFrame* frame,
        void* stream,
        nuint streamSize,
        NativeMethods.SceneMetrics* sceneMetrics,
        NativeMethods.SceneFrameMetrics* frameMetrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_render_scene_bands_borrowed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus RenderSceneBandsBorrowed(
        nint engine,
        NativeMethods.SceneFrame* frame,
        NativeMethods.SceneBand* bands,
        nuint bandCount,
        NativeMethods.SceneMetrics* sceneMetrics,
        NativeMethods.SceneFrameMetrics* frameMetrics);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_submit_scene_stream")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus SubmitSceneStream(
        nint engine,
        NativeMethods.SceneFrame* frame,
        void* stream,
        nuint streamSize,
        NativeMethods.SceneMetrics* sceneMetrics,
        NativeMethods.SceneFrameMetrics* frameMetrics);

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

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_set_frame_capture_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus SetFrameCaptureOptions(
        nint engine,
        NativeMethods.FrameCaptureOptions* options);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_engine_get_frame_capture_summary")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetFrameCaptureSummary(
        nint engine,
        NativeMethods.FrameCaptureSummary* summary);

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
        NativeMethods.SceneFrame* frame,
        byte* baselinePgfc,
        nuint baselinePgfcSize,
        uint requireFormalAttestation,
        uint* outGateFlags,
        uint* outBudgetViolations,
        NativeMethods.FrameCaptureSummary* outReplaySummary);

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

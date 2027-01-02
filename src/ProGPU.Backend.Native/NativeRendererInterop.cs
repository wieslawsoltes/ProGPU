namespace ProGPU.Backend.Native;

internal enum NativeRendererInteropKind : byte
{
    WgpuNative,
    Dawn
}

/// <summary>
/// Routes the unchanged stable renderer ABI to the selected native module.
/// The branch is fixed for an engine lifetime and performs no allocation.
/// </summary>
internal static unsafe class NativeRendererInterop
{
    internal static uint GetAbiVersion(NativeRendererInteropKind kind) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetNativeAbiVersion()
            : NativeMethods.GetAbiVersion();

    internal static byte GetInfo(
        NativeRendererInteropKind kind,
        NativeMethods.EngineInfo* info) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetInfo(info)
            : NativeMethods.GetInfo(info);

    internal static NativeRendererStatus ValidateScene(
        NativeRendererInteropKind kind,
        void* stream,
        nuint streamSize,
        NativeMethods.SceneMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.ValidateScene(stream, streamSize, metrics)
            : NativeMethods.ValidateScene(stream, streamSize, metrics);

    internal static NativeRendererStatus MarkDeviceLost(
        NativeRendererInteropKind kind,
        nint engine) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.MarkDeviceLost(engine)
            : NativeMethods.MarkDeviceLost(engine);

    internal static void Destroy(
        NativeRendererInteropKind kind,
        nint engine)
    {
        if (kind == NativeRendererInteropKind.Dawn)
        {
            NativeDawnMethods.Destroy(engine);
        }
        else
        {
            NativeMethods.Destroy(engine);
        }
    }

    internal static NativeRendererStatus UpdateScene(
        NativeRendererInteropKind kind,
        nint engine,
        void* stream,
        nuint streamSize,
        NativeMethods.SceneMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.UpdateScene(
                engine, stream, streamSize, metrics)
            : NativeMethods.UpdateScene(
                engine, stream, streamSize, metrics);

    internal static NativeRendererStatus BindSceneExternalImages(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.SceneExternalImageBinding* bindings,
        nuint bindingCount) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.BindSceneExternalImages(
                engine, bindings, bindingCount)
            : NativeMethods.BindSceneExternalImages(
                engine, bindings, bindingCount);

    internal static NativeRendererStatus RenderScene(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.SceneFrame* frame,
        NativeMethods.SceneFrameMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.RenderScene(engine, frame, metrics)
            : NativeMethods.RenderScene(engine, frame, metrics);

    internal static NativeRendererStatus BeginHitTest(
        NativeRendererInteropKind kind,
        nint engine,
        NativeGpuHitTestQuery* query,
        ulong* requestToken) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.BeginHitTest(engine, query, requestToken)
            : NativeMethods.BeginHitTest(engine, query, requestToken);

    internal static NativeRendererStatus PollHitTest(
        NativeRendererInteropKind kind,
        nint engine,
        ulong requestToken,
        NativeGpuHitTestResult* results,
        uint resultCapacity,
        uint* resultCount,
        NativeGpuHitTestResult* summary,
        byte* complete) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.PollHitTest(
                engine,
                requestToken,
                results,
                resultCapacity,
                resultCount,
                summary,
                complete)
            : NativeMethods.PollHitTest(
                engine,
                requestToken,
                results,
                resultCapacity,
                resultCount,
                summary,
                complete);

    internal static NativeRendererStatus WaitHitTest(
        NativeRendererInteropKind kind,
        nint engine,
        ulong requestToken,
        NativeGpuHitTestResult* results,
        uint resultCapacity,
        uint* resultCount,
        NativeGpuHitTestResult* summary) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.WaitHitTest(
                engine, requestToken, results, resultCapacity, resultCount, summary)
            : NativeMethods.WaitHitTest(
                engine, requestToken, results, resultCapacity, resultCount, summary);

    internal static NativeRendererStatus GetHitTestIndex(
        NativeRendererInteropKind kind, nint engine,
        NativeSceneHitTestIndex* index, byte* hasIndex, byte* uploaded) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetHitTestIndex(engine, index, hasIndex, uploaded)
            : NativeMethods.GetHitTestIndex(engine, index, hasIndex, uploaded);

    internal static NativeRendererStatus Render(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.Frame* frame,
        NativeMethods.FrameMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.Render(engine, frame, metrics)
            : NativeMethods.Render(engine, frame, metrics);

    internal static NativeRendererStatus RenderAnalytic(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.AnalyticFrame* frame,
        NativeMethods.AnalyticFrameMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.RenderAnalytic(engine, frame, metrics)
            : NativeMethods.RenderAnalytic(engine, frame, metrics);

    internal static NativeRendererStatus RenderGeometry(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.GeometryFrame* frame,
        NativeMethods.GeometryFrameMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.RenderGeometry(engine, frame, metrics)
            : NativeMethods.RenderGeometry(engine, frame, metrics);

    internal static NativeRendererStatus RenderPaths(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.PathFrame* frame,
        NativeMethods.PathFrameMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.RenderPaths(engine, frame, metrics)
            : NativeMethods.RenderPaths(engine, frame, metrics);

    internal static NativeRendererStatus RenderGlyphs(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.GlyphFrame* frame,
        NativeMethods.GlyphFrameMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.RenderGlyphs(engine, frame, metrics)
            : NativeMethods.RenderGlyphs(engine, frame, metrics);

    internal static NativeRendererStatus RenderImage(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.ImageFrame* frame,
        NativeMethods.ImageFrameMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.RenderImage(engine, frame, metrics)
            : NativeMethods.RenderImage(engine, frame, metrics);

    internal static NativeRendererStatus GetLastSubmission(
        NativeRendererInteropKind kind,
        nint engine,
        ulong* submissionIndex) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetLastSubmission(engine, submissionIndex)
            : NativeMethods.GetLastSubmission(engine, submissionIndex);

    internal static NativeRendererStatus GetCacheRasterLimits(
        NativeRendererInteropKind kind, nint engine, NativeCacheRasterLimits* limits) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetCacheRasterLimits(engine, limits)
            : NativeMethods.GetCacheRasterLimits(engine, limits);

    internal static NativeRendererStatus GetGpuMemorySnapshot(
        NativeRendererInteropKind kind, nint engine, NativeGpuMemorySnapshot* snapshot) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetGpuMemorySnapshot(engine, snapshot)
            : NativeMethods.GetGpuMemorySnapshot(engine, snapshot);

    internal static NativeRendererStatus GetLayerMetrics(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.LayerMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetLayerMetrics(engine, metrics)
            : NativeMethods.GetLayerMetrics(engine, metrics);

    internal static NativeRendererStatus PollSubmission(
        NativeRendererInteropKind kind,
        nint engine,
        ulong submissionIndex,
        byte wait,
        byte* complete) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.PollSubmission(
                engine, submissionIndex, wait, complete)
            : NativeMethods.PollSubmission(
                engine, submissionIndex, wait, complete);

    internal static nuint GetLastError(
        NativeRendererInteropKind kind,
        nint engine,
        byte* destination,
        nuint destinationSize) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetLastError(
                engine, destination, destinationSize)
            : NativeMethods.GetLastError(
                engine, destination, destinationSize);

    internal static NativeRendererStatus AdoptOwnerThread(
        NativeRendererInteropKind kind, nint engine) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.AdoptOwnerThread(engine)
            : NativeMethods.AdoptOwnerThread(engine);

    internal static NativeRendererStatus UpdateSceneDelta(
        NativeRendererInteropKind kind, nint engine, NativeSceneDelta* delta, NativeMethods.SceneMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.UpdateSceneDelta(engine, delta, metrics)
            : NativeMethods.UpdateSceneDelta(engine, delta, metrics);

    internal static NativeRendererStatus SetSceneBudget(
        NativeRendererInteropKind kind, nint engine, ulong bytes) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.SetSceneBudget(engine, bytes)
            : NativeMethods.SetSceneBudget(engine, bytes);

    internal static NativeRendererStatus ReleaseScene(
        NativeRendererInteropKind kind, nint engine, ulong sceneId) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.ReleaseScene(engine, sceneId)
            : NativeMethods.ReleaseScene(engine, sceneId);

    internal static NativeRendererStatus GetSceneStoreMetrics(
        NativeRendererInteropKind kind, nint engine, NativeSceneStoreMetrics* metrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetSceneStoreMetrics(engine, metrics)
            : NativeMethods.GetSceneStoreMetrics(engine, metrics);

    internal static NativeRendererStatus TakeUploadCounters(
        NativeRendererInteropKind kind, nint engine, NativeUploadCounters* counters) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.TakeUploadCounters(engine, counters)
            : NativeMethods.TakeUploadCounters(engine, counters);

    internal static NativeRendererStatus RegisterGlyphOutlines(
        NativeRendererInteropKind kind,
        nint engine,
        NativeRegisteredGlyphOutline* outlines,
        nuint outlineCount,
        NativePathSegment* segments,
        nuint segmentCount) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.RegisterGlyphOutlines(engine, outlines, outlineCount, segments, segmentCount)
            : NativeMethods.RegisterGlyphOutlines(engine, outlines, outlineCount, segments, segmentCount);

    internal static NativeRendererStatus ReleaseGlyphFace(
        NativeRendererInteropKind kind, nint engine, ulong faceId) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.ReleaseGlyphFace(engine, faceId)
            : NativeMethods.ReleaseGlyphFace(engine, faceId);

    internal static NativeRendererStatus RenderSceneBorrowed(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.SceneFrame* frame,
        void* stream,
        nuint streamSize,
        NativeMethods.SceneMetrics* sceneMetrics,
        NativeMethods.SceneFrameMetrics* frameMetrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.RenderSceneBorrowed(engine, frame, stream, streamSize, sceneMetrics, frameMetrics)
            : NativeMethods.RenderSceneBorrowed(engine, frame, stream, streamSize, sceneMetrics, frameMetrics);

    internal static NativeRendererStatus RenderSceneBandsBorrowed(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.SceneFrame* frame,
        NativeMethods.SceneBand* bands,
        nuint bandCount,
        NativeMethods.SceneMetrics* sceneMetrics,
        NativeMethods.SceneFrameMetrics* frameMetrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.RenderSceneBandsBorrowed(engine, frame, bands, bandCount, sceneMetrics, frameMetrics)
            : NativeMethods.RenderSceneBandsBorrowed(engine, frame, bands, bandCount, sceneMetrics, frameMetrics);

    internal static NativeRendererStatus SubmitSceneStream(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.SceneFrame* frame,
        void* stream,
        nuint streamSize,
        NativeMethods.SceneMetrics* sceneMetrics,
        NativeMethods.SceneFrameMetrics* frameMetrics) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.SubmitSceneStream(engine, frame, stream, streamSize, sceneMetrics, frameMetrics)
            : NativeMethods.SubmitSceneStream(engine, frame, stream, streamSize, sceneMetrics, frameMetrics);

    internal static NativeRendererStatus TrimMemory(
        NativeRendererInteropKind kind, nint engine) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.TrimMemory(engine)
            : NativeMethods.TrimMemory(engine);

    internal static NativeRendererStatus SetPresentCopy(
        NativeRendererInteropKind kind, nint engine, nuint sourceTexture, nuint destinationTexture) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.SetPresentCopy(engine, sourceTexture, destinationTexture)
            : NativeMethods.SetPresentCopy(engine, sourceTexture, destinationTexture);

    internal static NativeRendererStatus GetMemoryCensus(
        NativeRendererInteropKind kind, nint engine, NativeMemoryCensus* census) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetMemoryCensus(engine, census)
            : NativeMethods.GetMemoryCensus(engine, census);

    internal static NativeRendererStatus ReadFrameCounters(
        NativeRendererInteropKind kind, nint engine, NativeFrameCounters* counters) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.ReadFrameCounters(engine, counters)
            : NativeMethods.ReadFrameCounters(engine, counters);

    internal static NativeRendererStatus WritePipelineRecord(
        NativeRendererInteropKind kind, nint engine, void* buffer, nuint capacity, nuint* written) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.WritePipelineRecord(engine, buffer, capacity, written)
            : NativeMethods.WritePipelineRecord(engine, buffer, capacity, written);

    internal static NativeRendererStatus ReadPipelineRecord(
        NativeRendererInteropKind kind, nint engine, void* bytes, nuint length) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.ReadPipelineRecord(engine, bytes, length)
            : NativeMethods.ReadPipelineRecord(engine, bytes, length);

    internal static NativeRendererStatus GetPipelineRecordInfo(
        NativeRendererInteropKind kind, nint engine, NativePipelineRecordInfo* info) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetPipelineRecordInfo(engine, info)
            : NativeMethods.GetPipelineRecordInfo(engine, info);

    internal static NativeRendererStatus Prewarm(
        NativeRendererInteropKind kind, nint engine) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.Prewarm(engine)
            : NativeMethods.Prewarm(engine);

    internal static NativeRendererStatus GetPrewarmStatus(
        NativeRendererInteropKind kind, nint engine, NativePrewarmStatus* status) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetPrewarmStatus(engine, status)
            : NativeMethods.GetPrewarmStatus(engine, status);

    internal static NativeRendererStatus WaitPrewarm(
        NativeRendererInteropKind kind, nint engine) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.WaitPrewarm(engine)
            : NativeMethods.WaitPrewarm(engine);

    internal static NativeRendererStatus SetFrameCaptureOptions(
        NativeRendererInteropKind kind, nint engine, NativeMethods.FrameCaptureOptions* options) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.SetFrameCaptureOptions(engine, options)
            : NativeMethods.SetFrameCaptureOptions(engine, options);

    internal static NativeRendererStatus GetFrameCaptureSummary(
        NativeRendererInteropKind kind, nint engine, NativeMethods.FrameCaptureSummary* summary) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.GetFrameCaptureSummary(engine, summary)
            : NativeMethods.GetFrameCaptureSummary(engine, summary);

    internal static NativeRendererStatus ExportFrameCapture(
        NativeRendererInteropKind kind, nint engine, byte* destination, nuint destinationCapacity, nuint* writtenBytes) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.ExportFrameCapture(engine, destination, destinationCapacity, writtenBytes)
            : NativeMethods.ExportFrameCapture(engine, destination, destinationCapacity, writtenBytes);

    internal static NativeRendererStatus VerifyFrameCaptureReplay(
        NativeRendererInteropKind kind,
        nint engine,
        byte* baselinePgfc,
        nuint baselinePgfcSize,
        uint requireFormalAttestation,
        uint* outGateFlags,
        uint* outBudgetViolations) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.VerifyFrameCaptureReplay(
                engine, baselinePgfc, baselinePgfcSize, requireFormalAttestation, outGateFlags, outBudgetViolations)
            : NativeMethods.VerifyFrameCaptureReplay(
                engine, baselinePgfc, baselinePgfcSize, requireFormalAttestation, outGateFlags, outBudgetViolations);

    internal static NativeRendererStatus ReplayFrameCapture(
        NativeRendererInteropKind kind,
        nint engine,
        NativeMethods.SceneFrame* frame,
        byte* baselinePgfc,
        nuint baselinePgfcSize,
        uint requireFormalAttestation,
        uint* outGateFlags,
        uint* outBudgetViolations,
        NativeMethods.FrameCaptureSummary* outReplaySummary) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.ReplayFrameCapture(
                engine, frame, baselinePgfc, baselinePgfcSize, requireFormalAttestation, outGateFlags, outBudgetViolations, outReplaySummary)
            : NativeMethods.ReplayFrameCapture(
                engine, frame, baselinePgfc, baselinePgfcSize, requireFormalAttestation, outGateFlags, outBudgetViolations, outReplaySummary);

    internal static NativeRendererStatus ExportFrameCaptureChromeTrace(
        NativeRendererInteropKind kind, nint engine, byte* destination, nuint destinationCapacity, nuint* writtenBytes) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.ExportFrameCaptureChromeTrace(engine, destination, destinationCapacity, writtenBytes)
            : NativeMethods.ExportFrameCaptureChromeTrace(engine, destination, destinationCapacity, writtenBytes);

    internal static NativeRendererStatus ExportFrameCaptureOverdrawRgba8(
        NativeRendererInteropKind kind,
        nint engine,
        byte* destination,
        nuint destinationCapacity,
        uint* outWidth,
        uint* outHeight,
        nuint* writtenBytes) =>
        kind == NativeRendererInteropKind.Dawn
            ? NativeDawnMethods.ExportFrameCaptureOverdrawRgba8(
                engine, destination, destinationCapacity, outWidth, outHeight, writtenBytes)
            : NativeMethods.ExportFrameCaptureOverdrawRgba8(
                engine, destination, destinationCapacity, outWidth, outHeight, writtenBytes);
}

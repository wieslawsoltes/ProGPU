using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Vector;
using Silk.NET.WebGPU;

namespace ProGPU.Compute;

/// <summary>
/// Compute-driven Vello-style sparse-strip vector rendering engine.
/// Executes adaptive GPU curve flattening, 4x4 tile clipping/binning, GPU bitonic sort,
/// parallel prefix-sum tile/row compaction, exact Green's Theorem analytical area integration
/// with backdrop propagation, painter-ordered sparse-strip coalescing, and hardware-blended
/// indirect instanced strip compositing (with RasterShader hybrid, SIMD CPU, and Scalar CPU
/// fallbacks via <see cref="GpuComputeExecutionPolicy"/>).
/// </summary>
public sealed unsafe class SparseStripVectorEngine : IDisposable
{
    private const uint DefaultMaxFlatLines = 65536u;
    private const uint DefaultMaxTileSegments = 65536u;
    private const uint DefaultMaxActiveTiles = 65536u;
    private const uint DefaultMaxActiveRows = 32768u;
    private const uint DefaultMaxStrips = 65536u;
    private const uint DefaultMaxAlphaCols = 262144u;

    private readonly WgpuContext _context;
    private readonly RenderPipelineCache _pipelineCache;
    private readonly GpuComputeExecutionPreference _executionPreference;
    private readonly GpuComputeExecutionPath _resolvedExecutionPath;

    private struct ComputeStage
    {
        public BindGroupLayout* Bgl0;
        public BindGroupLayout* Bgl1;
        public PipelineLayout* PipelineLayout;
        public ComputePipeline* Pipeline;
    }

    private ShaderModule* _computeModule;
    private ShaderModule* _compositeModule;
    private BindGroupLayout* _compositeBindGroupLayout;
    private PipelineLayout* _compositePipelineLayout;

    private ComputeStage _flattenStage;
    private ComputeStage _prepareBinStage;
    private ComputeStage _binTilesStage;
    private ComputeStage _prepareSortStage;
    private ComputeStage _padSortStage;
    private ComputeStage _bitonicLocalStage;
    private ComputeStage _bitonicStepStage;
    private ComputeStage _bitonicMergeLocalStage;
    private ComputeStage _scanTilesLocalStage;
    private ComputeStage _scanBlocksStage;
    private ComputeStage _scatterTilesStage;
    private ComputeStage _rasterizeTilesStage;
    private ComputeStage _countRowsStage;
    private ComputeStage _scanRowsLocalStage;
    private ComputeStage _scanRowBlocksStage;
    private ComputeStage _emitStripsStage;
    private ComputeStage _fineCompositeStage;

    // Frame input staging lists
    private readonly List<SparsePathDescriptor> _paths = new();
    private readonly List<SparseCurveSegment> _rawSegments = new();
    private readonly List<SparseGradientStop> _gradientStops = new();
    private readonly SparseStripBuildOutput _cpuHybridOutput = new();

    // Retained GPU buffers
    private GpuBuffer? _uniformsBuffer;
    private GpuBuffer? _compositeUniformsBuffer;
    private GpuBuffer? _pathsBuffer;
    private GpuBuffer? _rawSegmentsBuffer;
    private GpuBuffer? _flatLinesBuffer;
    private GpuBuffer? _countersBuffer;
    private GpuBuffer? _indirectSlotsBuffer;
    private GpuBuffer? _tileSegmentsBuffer;
    private GpuBuffer? _sortEntriesBuffer;
    private GpuBuffer? _sortStepUniformsBuffer;
    private GpuBuffer? _sortStepSpecsBuffer;
    private GpuBuffer? _tileScanMetaBuffer;
    private GpuBuffer? _blockTotalsBuffer;
    private GpuBuffer? _activeTilesBuffer;
    private GpuBuffer? _activeRowsBuffer;
    private GpuBuffer? _tileLocalAreasBuffer;
    private GpuBuffer? _sparseStripsBuffer;
    private GpuBuffer? _stripAlphasBuffer;
    private GpuBuffer? _drawIndirectBuffer;
    private GpuBuffer? _gradientStopsBuffer;
    private GpuBuffer? _computePixelsBuffer;

    private uint _maxFlatLines = DefaultMaxFlatLines;
    private uint _maxTileSegments = DefaultMaxTileSegments;
    private uint _maxActiveTiles = DefaultMaxActiveTiles;
    private uint _maxActiveRows = DefaultMaxActiveRows;
    private uint _maxStrips = DefaultMaxStrips;
    private uint _maxAlphaCols = DefaultMaxAlphaCols;

    private SparseSortStepSpec[] _sortStepSpecs = Array.Empty<SparseSortStepSpec>();
    private uint _lastViewportWidth;
    private uint _lastViewportHeight;
    private float _lastDpiScale = 1f;
    private uint _lastCpuStripCount;
    private bool _computeEncodedThisFrame;
    private bool _isDisposed;
    private readonly List<nint> _retainedFrameBindGroups = new();

    public SparseStripVectorEngine(
        WgpuContext context,
        GpuComputeExecutionPreference executionPreference = GpuComputeExecutionPreference.Fastest)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _executionPreference = executionPreference;
        _resolvedExecutionPath = GpuComputeExecutionPolicy.ResolveSparseStripVector(
            executionPreference,
            context.AdapterBackendType,
            context.AdapterName);
        _pipelineCache = new RenderPipelineCache(context);
    }

    public GpuComputeExecutionPreference ExecutionPreference => _executionPreference;
    public GpuComputeExecutionPath ResolvedExecutionPath => _resolvedExecutionPath;
    public int PathCount => _paths.Count;
    public int RawSegmentCount => _rawSegments.Count;
    public uint LastCpuHybridStripCount => _lastCpuStripCount;
    public bool HasQueuedPaths => _paths.Count > 0 && _rawSegments.Count > 0;

    public void BeginFrame()
    {
        ReleaseRetainedFrameBindGroups();
        _paths.Clear();
        _rawSegments.Clear();
        _gradientStops.Clear();
        _cpuHybridOutput.Clear();
        _lastCpuStripCount = 0u;
        _computeEncodedThisFrame = false;
    }

    private void ReleaseRetainedFrameBindGroups()
    {
        for (int i = 0; i < _retainedFrameBindGroups.Count; i++)
        {
            BindGroup* bg = (BindGroup*)_retainedFrameBindGroups[i];
            if (bg != null)
            {
                _context.Api.BindGroupRelease(bg);
            }
        }
        _retainedFrameBindGroups.Clear();
    }

    /// <summary>
    /// Queues a filled <see cref="PathGeometry"/> for GPU sparse-strip rasterization.
    /// Zero CPU tessellation and zero PathAtlas allocations occur.
    /// </summary>
    public bool AddPath(
        PathGeometry path,
        in Matrix4x4 transform,
        Brush brush,
        float activeOpacity = 1f,
        Vector4? clipRect = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(brush);

        uint pathIndex = (uint)_paths.Count;
        int added = SparseStripPathExtractor.ExtractFillCurves(path, pathIndex, _rawSegments);
        if (added == 0)
        {
            return false;
        }

        Vector4 effectiveClip = clipRect ?? new Vector4(0f, 0f, 1e9f, 1e9f);
        _paths.Add(SparseStripPathExtractor.CreatePathDescriptor(
            in transform,
            brush,
            path.FillRule,
            activeOpacity,
            effectiveClip,
            _gradientStops));
        return true;
    }

    /// <summary>
    /// Queues raw analytic curves directly for a single path descriptor.
    /// </summary>
    public uint AddRawPath(in SparsePathDescriptor descriptor, ReadOnlySpan<SparseCurveSegment> segments)
    {
        uint pathIndex = (uint)_paths.Count;
        _paths.Add(descriptor);
        for (int i = 0; i < segments.Length; i++)
        {
            SparseCurveSegment seg = segments[i];
            seg.PathIndex = pathIndex;
            _rawSegments.Add(seg);
        }
        return pathIndex;
    }

    /// <summary>
    /// Appends gradient stops and returns the starting offset for custom path descriptors.
    /// </summary>
    public uint AddGradientStops(ReadOnlySpan<SparseGradientStop> stops)
    {
        uint offset = (uint)_gradientStops.Count;
        for (int i = 0; i < stops.Length; i++)
        {
            _gradientStops.Add(stops[i]);
        }
        return offset;
    }

    /// <summary>
    /// Encodes all GPU compute sparse-strip passes (or prepares the SIMD CPU hybrid strip
    /// buffers when <see cref="ResolvedExecutionPath"/> is <see cref="GpuComputeExecutionPath.RasterShader"/>)
    /// into <paramref name="encoder"/> prior to the render pass.
    /// </summary>
    public void EncodeComputePasses(
        CommandEncoder* encoder,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale,
        Vector4? clearColor = null)
    {
        if (_isDisposed) throw new ObjectDisposedException(nameof(SparseStripVectorEngine));
        _lastViewportWidth = viewportWidth;
        _lastViewportHeight = viewportHeight;
        _lastDpiScale = dpiScale;

        if (!HasQueuedPaths || viewportWidth == 0u || viewportHeight == 0u)
        {
            _computeEncodedThisFrame = false;
            return;
        }

        if (_resolvedExecutionPath == GpuComputeExecutionPath.RasterShader)
        {
            PrepareHybridCpuStrips(viewportWidth, viewportHeight, dpiScale);
            _computeEncodedThisFrame = true;
            return;
        }

        if (_resolvedExecutionPath != GpuComputeExecutionPath.NativeCompute)
        {
            _computeEncodedThisFrame = false;
            return;
        }

        EnsureComputePipelines();
        EnsureGpuBuffers(viewportWidth, viewportHeight, dpiScale, clearColor ?? Vector4.Zero);

        var passDesc = new ComputePassDescriptor();
        ComputePassEncoder* pass = _context.Api.CommandEncoderBeginComputePass(encoder, &passDesc);

        // Stage 1: Adaptive GPU curve flattening
        BindGroup* flattenBg0 = CreateComputeBindGroup0(_flattenStage.Bgl0, [0, 1, 2, 3, 4]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _flattenStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, flattenBg0, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroups(pass, ((uint)_rawSegments.Count + 63u) / 64u, 1u, 1u);

        // Stage 1b: Prepare indirect dispatch for binning
        BindGroup* prepBinBg0 = CreateComputeBindGroup0(_prepareBinStage.Bgl0, [0, 4, 5]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _prepareBinStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, prepBinBg0, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroups(pass, 1u, 1u, 1u);

        // Stage 2: 4x4 tile clipping & binning (indirect)
        BindGroup* binBg0 = CreateComputeBindGroup0(_binTilesStage.Bgl0, [0, 3, 4, 6, 7]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _binTilesStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, binBg0, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer!.BufferPtr, SparseStripConstants.IndirectBin * 16ul);

        // Stage 2b: Prepare sort + scan indirect dispatch args
        BindGroup* prepSortBg0 = CreateComputeBindGroup0(_prepareSortStage.Bgl0, [0, 4, 5, 9]);
        BindGroup* prepSortBg1 = CreateComputeBindGroup1(_prepareSortStage.Bgl1, [7]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _prepareSortStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, prepSortBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, prepSortBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroups(pass, 1u, 1u, 1u);

        // Stage 3a: Pad trailing sort slots to power of two
        BindGroup* padBg0 = CreateComputeBindGroup0(_padSortStage.Bgl0, [4, 7]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _padSortStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, padBg0, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectPad * 16ul);

        // Stage 3b: Workgroup-local bitonic sort (k = 2..512)
        BindGroup* sortLocalBg0 = CreateComputeBindGroup0(_bitonicLocalStage.Bgl0, [7]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _bitonicLocalStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, sortLocalBg0, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectSortLocal * 16ul);

        // Stage 3c: Outer bitonic stages (k = 1024..maxTileSegments) using dynamic uniform offsets
        BindGroup* stepBg0 = CreateComputeBindGroup0(_bitonicStepStage.Bgl0, [4, 7, 8]);
        BindGroup* mergeBg0 = CreateComputeBindGroup0(_bitonicMergeLocalStage.Bgl0, [7, 8]);
        for (int s = 0; s < _sortStepSpecs.Length; s++)
        {
            uint dynOffset = (uint)s * 256u;
            ulong indirectOffset = (SparseStripConstants.IndirectSortStepsBase + (uint)s) * 16ul;
            if (_sortStepSpecs[s].IsLocalMerge != 0u)
            {
                _context.Api.ComputePassEncoderSetPipeline(pass, _bitonicMergeLocalStage.Pipeline);
                _context.Api.ComputePassEncoderSetBindGroup(pass, 0, mergeBg0, 1, &dynOffset);
            }
            else
            {
                _context.Api.ComputePassEncoderSetPipeline(pass, _bitonicStepStage.Pipeline);
                _context.Api.ComputePassEncoderSetBindGroup(pass, 0, stepBg0, 1, &dynOffset);
            }
            _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(pass, _indirectSlotsBuffer.BufferPtr, indirectOffset);
        }

        // Stage 4a: Local prefix scan of unique active tiles & active rows
        BindGroup* scanTilesBg0 = CreateComputeBindGroup0(_scanTilesLocalStage.Bgl0, [4, 7]);
        BindGroup* scanTilesBg1 = CreateComputeBindGroup1(_scanTilesLocalStage.Bgl1, [0, 1]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _scanTilesLocalStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, scanTilesBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, scanTilesBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectScanTilesLocal * 16ul);

        // Stage 4b: Global block-totals scan (single-workgroup direct dispatch avoids
        // conflicting INDIRECT + STORAGE_READ_WRITE usage on _indirectSlotsBuffer).
        BindGroup* scanBlocksBg0 = CreateComputeBindGroup0(_scanBlocksStage.Bgl0, [0, 4, 5]);
        BindGroup* scanBlocksBg1 = CreateComputeBindGroup1(_scanBlocksStage.Bgl1, [1]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _scanBlocksStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, scanBlocksBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, scanBlocksBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroups(pass, 1u, 1u, 1u);

        // Stage 4c: Scatter sorted active tiles & rows
        BindGroup* scatterBg0 = CreateComputeBindGroup0(_scatterTilesStage.Bgl0, [0, 4, 7]);
        BindGroup* scatterBg1 = CreateComputeBindGroup1(_scatterTilesStage.Bgl1, [0, 1, 2, 3]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _scatterTilesStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, scatterBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, scatterBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectScatterTiles * 16ul);

        // Stage 4d: Exact Green's Theorem 4x4 analytical tile rasterization
        BindGroup* rasterBg0 = CreateComputeBindGroup0(_rasterizeTilesStage.Bgl0, [4, 6, 7]);
        BindGroup* rasterBg1 = CreateComputeBindGroup1(_rasterizeTilesStage.Bgl1, [2, 4]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _rasterizeTilesStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, rasterBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, rasterBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectRasterizeTiles * 16ul);

        // Stage 4e: Count strips & alpha columns per active row
        BindGroup* countRowsBg0 = CreateComputeBindGroup0(_countRowsStage.Bgl0, [0, 1, 4]);
        BindGroup* countRowsBg1 = CreateComputeBindGroup1(_countRowsStage.Bgl1, [2, 3]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _countRowsStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, countRowsBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, countRowsBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectCountRows * 16ul);

        // Stage 4f: Scan row strip & alpha offsets
        BindGroup* scanRowsBg0 = CreateComputeBindGroup0(_scanRowsLocalStage.Bgl0, [4]);
        BindGroup* scanRowsBg1 = CreateComputeBindGroup1(_scanRowsLocalStage.Bgl1, [1, 3]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _scanRowsLocalStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, scanRowsBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, scanRowsBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectScanRowsLocal * 16ul);

        BindGroup* scanRowBlocksBg0 = CreateComputeBindGroup0(_scanRowBlocksStage.Bgl0, [0, 4]);
        BindGroup* scanRowBlocksBg1 = CreateComputeBindGroup1(_scanRowBlocksStage.Bgl1, [1, 7]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _scanRowBlocksStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, scanRowBlocksBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, scanRowBlocksBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroups(pass, 1u, 1u, 1u);

        // Stage 4g: Emit coalesced painter-ordered sparse strips and packed alpha columns
        BindGroup* emitBg0 = CreateComputeBindGroup0(_emitStripsStage.Bgl0, [0, 4]);
        BindGroup* emitBg1 = CreateComputeBindGroup1(_emitStripsStage.Bgl1, [1, 2, 3, 4, 5, 6]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _emitStripsStage.Pipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, emitBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, emitBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectEmitStrips * 16ul);

        _context.Api.ComputePassEncoderEnd(pass);
        _context.Api.ComputePassEncoderRelease(pass);

        // Release transient bind groups (the command buffer retains references until submission completes).
        ReleaseBindGroup(flattenBg0);
        ReleaseBindGroup(prepBinBg0);
        ReleaseBindGroup(binBg0);
        ReleaseBindGroup(prepSortBg0);
        ReleaseBindGroup(prepSortBg1);
        ReleaseBindGroup(padBg0);
        ReleaseBindGroup(sortLocalBg0);
        ReleaseBindGroup(stepBg0);
        ReleaseBindGroup(mergeBg0);
        ReleaseBindGroup(scanTilesBg0);
        ReleaseBindGroup(scanTilesBg1);
        ReleaseBindGroup(scanBlocksBg0);
        ReleaseBindGroup(scanBlocksBg1);
        ReleaseBindGroup(scatterBg0);
        ReleaseBindGroup(scatterBg1);
        ReleaseBindGroup(rasterBg0);
        ReleaseBindGroup(rasterBg1);
        ReleaseBindGroup(countRowsBg0);
        ReleaseBindGroup(countRowsBg1);
        ReleaseBindGroup(scanRowsBg0);
        ReleaseBindGroup(scanRowsBg1);
        ReleaseBindGroup(scanRowBlocksBg0);
        ReleaseBindGroup(scanRowBlocksBg1);
        ReleaseBindGroup(emitBg0);
        ReleaseBindGroup(emitBg1);

        _computeEncodedThisFrame = true;
    }

    /// <summary>
    /// Draws all generated sparse strips inside an active graphics render pass using
    /// hardware premultiplied alpha blending (via <c>drawIndirect</c> in NativeCompute mode
    /// or instanced <c>draw</c> in RasterShader hybrid mode).
    /// </summary>
    public void DrawStrips(
        RenderPassEncoder* pass,
        TextureFormat targetFormat,
        uint sampleCount = 1u,
        GpuBlendMode blendMode = GpuBlendMode.SrcOver)
    {
        if (!_computeEncodedThisFrame || _compositeUniformsBuffer == null || _sparseStripsBuffer == null)
        {
            return;
        }
        if (_resolvedExecutionPath == GpuComputeExecutionPath.RasterShader && _lastCpuStripCount == 0u)
        {
            return;
        }

        EnsureCompositeShaderModule();
        EnsureCompositeLayouts();
        string pipelineKey = $"SparseStripComposite_{targetFormat}_{sampleCount}_{blendMode}";
        RenderPipeline* pipeline = _pipelineCache.GetOrCreateRenderPipeline(
            pipelineKey,
            _compositeModule,
            vertexEntry: "vs_sparse_strip",
            fragmentEntry: "fs_sparse_strip",
            targetFormat: targetFormat,
            topology: PrimitiveTopology.TriangleList,
            vertexBufferLayouts: null,
            enableBlend: true,
            sampleCount: Math.Max(1u, sampleCount),
            cullMode: CullMode.None,
            blendMode: blendMode,
            pipelineLayout: _compositePipelineLayout,
            sourceAlphaMode: GpuTextureAlphaMode.Premultiplied);

        var entries = stackalloc BindGroupEntry[5];
        entries[0] = new BindGroupEntry { Binding = 0, Buffer = _compositeUniformsBuffer.BufferPtr, Offset = 0, Size = _compositeUniformsBuffer.Size };
        entries[1] = new BindGroupEntry { Binding = 1, Buffer = _pathsBuffer!.BufferPtr, Offset = 0, Size = _pathsBuffer.Size };
        entries[2] = new BindGroupEntry { Binding = 2, Buffer = _sparseStripsBuffer.BufferPtr, Offset = 0, Size = _sparseStripsBuffer.Size };
        entries[3] = new BindGroupEntry { Binding = 3, Buffer = _stripAlphasBuffer!.BufferPtr, Offset = 0, Size = _stripAlphasBuffer.Size };
        entries[4] = new BindGroupEntry { Binding = 4, Buffer = _gradientStopsBuffer!.BufferPtr, Offset = 0, Size = _gradientStopsBuffer.Size };

        var bgDesc = new BindGroupDescriptor { Layout = _compositeBindGroupLayout, EntryCount = 5, Entries = entries };
        BindGroup* bindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &bgDesc);
        if (bindGroup == null)
        {
            throw new InvalidOperationException("Failed to create SparseStrip composite bind group.");
        }

        _context.Api.RenderPassEncoderSetPipeline(pass, pipeline);
        _context.Api.RenderPassEncoderSetBindGroup(pass, 0, bindGroup, 0, null);

        if (_resolvedExecutionPath == GpuComputeExecutionPath.RasterShader)
        {
            _context.Api.RenderPassEncoderDraw(pass, 6u, _lastCpuStripCount, 0u, 0u);
        }
        else if (_context.Api is IWebGpuRenderPassExtendedApi extendedApi)
        {
            extendedApi.RenderPassEncoderDrawIndirect(pass, _drawIndirectBuffer!.BufferPtr, 0ul);
        }
        else
        {
            ReleaseBindGroup(bindGroup);
            throw new NotSupportedException(
                "SparseStripVectorEngine requires IWebGpuRenderPassExtendedApi for GPU-driven indirect strip drawing.");
        }

        ReleaseBindGroup(bindGroup);
    }

    /// <summary>
    /// End-to-end rendering into a premultiplied RGBA8 pixel buffer honoring the configured
    /// <see cref="ExecutionPreference"/> (NativeCompute pure-compute, RasterShader GPU-composite,
    /// IntrinsicSimdCpu, or ScalarCpu). Also reports GPU counters when NativeCompute runs.
    /// </summary>
    public SparseCounters RenderToRgbaBuffer(
        uint width,
        uint height,
        float dpiScale,
        Vector4 clearColor,
        Span<uint> rgbaPixels,
        bool usePureComputeComposite = false)
    {
        if (_isDisposed) throw new ObjectDisposedException(nameof(SparseStripVectorEngine));
        int pixelCount = checked((int)(width * height));

        if (_resolvedExecutionPath == GpuComputeExecutionPath.ScalarCpu)
        {
            SparseStripCpuRasterizer.RenderScalar(
                CollectionsMarshal.AsSpan(_paths),
                CollectionsMarshal.AsSpan(_rawSegments),
                CollectionsMarshal.AsSpan(_gradientStops),
                width, height, dpiScale, clearColor, rgbaPixels, _cpuHybridOutput);
            return new SparseCounters
            {
                FlatLineCount = (uint)_cpuHybridOutput.FlatLineCount,
                TileSegCount = (uint)_cpuHybridOutput.TileSegmentCount,
                ActiveTileCount = (uint)_cpuHybridOutput.ActiveTileCount,
                StripCount = (uint)_cpuHybridOutput.Strips.Count,
                AlphaColCount = (uint)_cpuHybridOutput.AlphaColumns.Count
            };
        }

        if (_resolvedExecutionPath == GpuComputeExecutionPath.IntrinsicSimdCpu)
        {
            SparseStripCpuRasterizer.RenderSimd(
                CollectionsMarshal.AsSpan(_paths),
                CollectionsMarshal.AsSpan(_rawSegments),
                CollectionsMarshal.AsSpan(_gradientStops),
                width, height, dpiScale, clearColor, rgbaPixels, _cpuHybridOutput);
            return new SparseCounters
            {
                FlatLineCount = (uint)_cpuHybridOutput.FlatLineCount,
                TileSegCount = (uint)_cpuHybridOutput.TileSegmentCount,
                ActiveTileCount = (uint)_cpuHybridOutput.ActiveTileCount,
                StripCount = (uint)_cpuHybridOutput.Strips.Count,
                AlphaColCount = (uint)_cpuHybridOutput.AlphaColumns.Count
            };
        }

        if (!HasQueuedPaths || width == 0u || height == 0u)
        {
            uint r = (uint)MathF.Round(Math.Clamp(clearColor.X * clearColor.W, 0f, 1f) * 255f);
            uint g = (uint)MathF.Round(Math.Clamp(clearColor.Y * clearColor.W, 0f, 1f) * 255f);
            uint b = (uint)MathF.Round(Math.Clamp(clearColor.Z * clearColor.W, 0f, 1f) * 255f);
            uint a = (uint)MathF.Round(Math.Clamp(clearColor.W, 0f, 1f) * 255f);
            rgbaPixels.Slice(0, pixelCount).Fill(r | (g << 8) | (b << 16) | (a << 24));
            return default;
        }

        SparseCounters finalCounters = default;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var encoderDesc = new CommandEncoderDescriptor();
            CommandEncoder* encoder = _context.Api.DeviceCreateCommandEncoder(_context.Device, &encoderDesc);
            EncodeComputePasses(encoder, width, height, dpiScale, clearColor);

            if (_resolvedExecutionPath == GpuComputeExecutionPath.NativeCompute && usePureComputeComposite)
            {
                uint byteSize = checked((uint)pixelCount * sizeof(uint));
                if (_computePixelsBuffer == null || _computePixelsBuffer.Size < byteSize)
                {
                    _computePixelsBuffer?.Dispose();
                    _computePixelsBuffer = new GpuBuffer(
                        _context,
                        Math.Max(256u, byteSize),
                        BufferUsage.Storage | BufferUsage.CopySrc,
                        "SparseStrip Compute Pixels");
                }

                BindGroup* compBg0 = CreateComputeBindGroup0(_fineCompositeStage.Bgl0, [0, 1, 4]);
                BindGroup* compBg1 = CreateComputeBindGroup1(_fineCompositeStage.Bgl1, [5, 6, 8, 9]);
                var passDesc = new ComputePassDescriptor();
                ComputePassEncoder* pass = _context.Api.CommandEncoderBeginComputePass(encoder, &passDesc);
                _context.Api.ComputePassEncoderSetPipeline(pass, _fineCompositeStage.Pipeline);
                _context.Api.ComputePassEncoderSetBindGroup(pass, 0, compBg0, 0, null);
                _context.Api.ComputePassEncoderSetBindGroup(pass, 1, compBg1, 0, null);
                _context.Api.ComputePassEncoderDispatchWorkgroups(pass, (width + 7u) / 8u, (height + 7u) / 8u, 1u);
                _context.Api.ComputePassEncoderEnd(pass);
                _context.Api.ComputePassEncoderRelease(pass);

                var cmdDesc = new CommandBufferDescriptor();
                CommandBuffer* cmd = _context.Api.CommandEncoderFinish(encoder, &cmdDesc);
                _context.Api.QueueSubmit(_context.Queue, 1, &cmd);
                _context.Api.CommandBufferRelease(cmd);
                _context.Api.CommandEncoderRelease(encoder);
                ReleaseBindGroup(compBg0);
                ReleaseBindGroup(compBg1);

                finalCounters = ReadBackCounters();
                if (attempt == 0 && TryGrowCapacitiesForOverflow(finalCounters.OverflowFlags))
                {
                    ReleaseRetainedFrameBindGroups();
                    continue;
                }

                _computePixelsBuffer.ReadBytes(MemoryMarshal.AsBytes(rgbaPixels.Slice(0, pixelCount)));
                return finalCounters;
            }

            // Graphics hardware strip composite into RGBA8Unorm render target
            using var target = new GpuTexture(
                _context,
                width,
                height,
                TextureFormat.Rgba8Unorm,
                TextureUsage.RenderAttachment | TextureUsage.CopySrc,
                "SparseStrip Render Target",
                alphaMode: GpuTextureAlphaMode.Premultiplied);

            var attachment = new RenderPassColorAttachment
            {
                View = target.ViewPtr,
                LoadOp = LoadOp.Clear,
                StoreOp = StoreOp.Store,
                ClearValue = new Silk.NET.WebGPU.Color
                {
                    R = clearColor.X * clearColor.W,
                    G = clearColor.Y * clearColor.W,
                    B = clearColor.Z * clearColor.W,
                    A = clearColor.W
                }
            };
            var rpDesc = new RenderPassDescriptor
            {
                ColorAttachmentCount = 1,
                ColorAttachments = &attachment
            };
            RenderPassEncoder* renderPass = _context.Api.CommandEncoderBeginRenderPass(encoder, &rpDesc);
            DrawStrips(renderPass, TextureFormat.Rgba8Unorm, 1u, GpuBlendMode.SrcOver);
            _context.Api.RenderPassEncoderEnd(renderPass);
            _context.Api.RenderPassEncoderRelease(renderPass);

            var finishDesc = new CommandBufferDescriptor();
            CommandBuffer* cmdBuf = _context.Api.CommandEncoderFinish(encoder, &finishDesc);
            _context.Api.QueueSubmit(_context.Queue, 1, &cmdBuf);
            _context.Api.CommandBufferRelease(cmdBuf);
            _context.Api.CommandEncoderRelease(encoder);

            if (_resolvedExecutionPath == GpuComputeExecutionPath.RasterShader)
            {
                byte[] readBytes = target.ReadPixels();
                MemoryMarshal.Cast<byte, uint>(readBytes.AsSpan(0, pixelCount * 4)).CopyTo(rgbaPixels);
                return new SparseCounters
                {
                    FlatLineCount = (uint)_cpuHybridOutput.FlatLineCount,
                    TileSegCount = (uint)_cpuHybridOutput.TileSegmentCount,
                    ActiveTileCount = (uint)_cpuHybridOutput.ActiveTileCount,
                    StripCount = _lastCpuStripCount,
                    AlphaColCount = (uint)_cpuHybridOutput.AlphaColumns.Count
                };
            }

            finalCounters = ReadBackCounters();
            if (attempt == 0 && TryGrowCapacitiesForOverflow(finalCounters.OverflowFlags))
            {
                ReleaseRetainedFrameBindGroups();
                continue;
            }

            byte[] gpuBytes = target.ReadPixels();
            MemoryMarshal.Cast<byte, uint>(gpuBytes.AsSpan(0, pixelCount * 4)).CopyTo(rgbaPixels);
            return finalCounters;
        }

        return finalCounters;
    }

    private bool TryGrowCapacitiesForOverflow(uint overflowFlags)
    {
        if (overflowFlags == 0u || _maxTileSegments >= (1u << 20))
        {
            return false;
        }

        bool grew = false;
        if ((overflowFlags & SparseStripConstants.OverflowFlatLines) != 0u && _maxFlatLines < (1u << 20))
        {
            _maxFlatLines = Math.Min(_maxFlatLines * 2u, 1u << 20);
            grew = true;
        }
        if ((overflowFlags & SparseStripConstants.OverflowTileSegs) != 0u && _maxTileSegments < (1u << 20))
        {
            _maxTileSegments = NextPowerOfTwo(Math.Min(_maxTileSegments * 2u, 1u << 20));
            _sortStepSpecs = Array.Empty<SparseSortStepSpec>();
            grew = true;
        }
        if ((overflowFlags & SparseStripConstants.OverflowActiveTiles) != 0u && _maxActiveTiles < (1u << 20))
        {
            _maxActiveTiles = Math.Min(_maxActiveTiles * 2u, 1u << 20);
            grew = true;
        }
        if ((overflowFlags & SparseStripConstants.OverflowActiveRows) != 0u && _maxActiveRows < (1u << 19))
        {
            _maxActiveRows = Math.Min(_maxActiveRows * 2u, 1u << 19);
            grew = true;
        }
        if ((overflowFlags & SparseStripConstants.OverflowStrips) != 0u && _maxStrips < (1u << 20))
        {
            _maxStrips = Math.Min(_maxStrips * 2u, 1u << 20);
            grew = true;
        }
        if ((overflowFlags & SparseStripConstants.OverflowAlphaCols) != 0u && _maxAlphaCols < (1u << 22))
        {
            _maxAlphaCols = Math.Min(_maxAlphaCols * 2u, 1u << 22);
            grew = true;
        }
        return grew;
    }

    public SparseCounters ReadBackCounters()
    {
        if (_countersBuffer == null)
        {
            return default;
        }
        SparseCounters result = default;
        _countersBuffer.ReadBytes(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref result, 1)));
        return result;
    }

    private void PrepareHybridCpuStrips(uint viewportWidth, uint viewportHeight, float dpiScale)
    {
        SparseStripCpuRasterizer.BuildStripsSimd(
            CollectionsMarshal.AsSpan(_paths),
            CollectionsMarshal.AsSpan(_rawSegments),
            viewportWidth,
            viewportHeight,
            dpiScale,
            _cpuHybridOutput);

        _lastCpuStripCount = (uint)_cpuHybridOutput.Strips.Count;
        uint alphaCount = Math.Max(1u, (uint)_cpuHybridOutput.AlphaColumns.Count);
        uint stripCount = Math.Max(1u, _lastCpuStripCount);

        EnsureCompositeUniforms(viewportWidth, viewportHeight, alphaCount, dpiScale);
        EnsureBuffer(ref _pathsBuffer, Math.Max(1u, (uint)_paths.Count) * (uint)sizeof(SparsePathDescriptor), BufferUsage.Storage | BufferUsage.CopyDst, "SparseStrip Paths");
        _pathsBuffer!.Write(CollectionsMarshal.AsSpan(_paths));

        EnsureBuffer(ref _sparseStripsBuffer, stripCount * (uint)sizeof(SparseStripRecord), BufferUsage.Storage | BufferUsage.CopyDst, "SparseStrip Strips");
        if (_lastCpuStripCount > 0u)
        {
            _sparseStripsBuffer!.Write(CollectionsMarshal.AsSpan(_cpuHybridOutput.Strips));
        }
        else
        {
            _sparseStripsBuffer!.WriteSingle(default(SparseStripRecord));
        }

        EnsureBuffer(ref _stripAlphasBuffer, alphaCount * sizeof(uint), BufferUsage.Storage | BufferUsage.CopyDst, "SparseStrip Alphas");
        if (_cpuHybridOutput.AlphaColumns.Count > 0)
        {
            _stripAlphasBuffer!.Write(CollectionsMarshal.AsSpan(_cpuHybridOutput.AlphaColumns));
        }
        else
        {
            _stripAlphasBuffer!.WriteSingle(0u);
        }

        EnsureBuffer(ref _gradientStopsBuffer, Math.Max(1u, (uint)_gradientStops.Count) * (uint)sizeof(SparseGradientStop), BufferUsage.Storage | BufferUsage.CopyDst, "SparseStrip Stops");
        if (_gradientStops.Count > 0)
        {
            _gradientStopsBuffer!.Write(CollectionsMarshal.AsSpan(_gradientStops));
        }
        else
        {
            _gradientStopsBuffer!.WriteSingle(default(SparseGradientStop));
        }
    }

    private void EnsureCompositeShaderModule()
    {
        if (_compositeModule == null)
        {
            _compositeModule = _pipelineCache.GetOrCreateShader(
                "SparseStripCompositeShader",
                Shaders.SparseStripCompositeShader,
                "SparseStripComposite");
        }
    }

    private void EnsureCompositeLayouts()
    {
        if (_compositePipelineLayout != null && _compositeBindGroupLayout != null)
        {
            return;
        }

        var entries = stackalloc BindGroupLayoutEntry[5];
        entries[0] = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Vertex | ShaderStage.Fragment,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.Uniform }
        };
        entries[1] = new BindGroupLayoutEntry
        {
            Binding = 1,
            Visibility = ShaderStage.Vertex | ShaderStage.Fragment,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.ReadOnlyStorage }
        };
        entries[2] = new BindGroupLayoutEntry
        {
            Binding = 2,
            Visibility = ShaderStage.Vertex,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.ReadOnlyStorage }
        };
        entries[3] = new BindGroupLayoutEntry
        {
            Binding = 3,
            Visibility = ShaderStage.Fragment,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.ReadOnlyStorage }
        };
        entries[4] = new BindGroupLayoutEntry
        {
            Binding = 4,
            Visibility = ShaderStage.Fragment,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.ReadOnlyStorage }
        };

        var bglDesc = new BindGroupLayoutDescriptor { EntryCount = 5, Entries = entries };
        _compositeBindGroupLayout = _context.Api.DeviceCreateBindGroupLayout(_context.Device, &bglDesc);
        if (_compositeBindGroupLayout == null)
        {
            throw new InvalidOperationException("Failed to create SparseStrip composite bind-group layout.");
        }

        BindGroupLayout* bgl = _compositeBindGroupLayout;
        var plDesc = new PipelineLayoutDescriptor { BindGroupLayoutCount = 1, BindGroupLayouts = &bgl };
        _compositePipelineLayout = _context.Api.DeviceCreatePipelineLayout(_context.Device, &plDesc);
        if (_compositePipelineLayout == null)
        {
            throw new InvalidOperationException("Failed to create SparseStrip composite pipeline layout.");
        }
    }

    private static BufferBindingType GetGroup0BindingType(uint binding) => binding switch
    {
        0u or 8u => BufferBindingType.Uniform,
        1u or 2u or 9u => BufferBindingType.ReadOnlyStorage,
        _ => BufferBindingType.Storage
    };

    private static BufferBindingType GetGroup1BindingType(uint binding) =>
        binding == 8u ? BufferBindingType.ReadOnlyStorage : BufferBindingType.Storage;

    private ComputeStage CreateComputeStage(
        string key,
        string entryPoint,
        ReadOnlySpan<uint> g0Bindings,
        ReadOnlySpan<uint> g1Bindings)
    {
        ComputeStage stage = default;
        var e0 = stackalloc BindGroupLayoutEntry[g0Bindings.Length];
        for (int i = 0; i < g0Bindings.Length; i++)
        {
            uint b = g0Bindings[i];
            e0[i] = new BindGroupLayoutEntry
            {
                Binding = b,
                Visibility = ShaderStage.Compute,
                Buffer = new BufferBindingLayout
                {
                    Type = GetGroup0BindingType(b),
                    HasDynamicOffset = b == 8u,
                    MinBindingSize = b == 8u ? 16ul : 0ul
                }
            };
        }
        var bgl0Desc = new BindGroupLayoutDescriptor { EntryCount = (uint)g0Bindings.Length, Entries = e0 };
        stage.Bgl0 = _context.Api.DeviceCreateBindGroupLayout(_context.Device, &bgl0Desc);
        if (stage.Bgl0 == null)
        {
            throw new InvalidOperationException($"Failed to create SparseStrip group-0 bind-group layout for '{entryPoint}'.");
        }

        var layouts = stackalloc BindGroupLayout*[2];
        layouts[0] = stage.Bgl0;
        uint layoutCount = 1u;

        if (!g1Bindings.IsEmpty)
        {
            var e1 = stackalloc BindGroupLayoutEntry[g1Bindings.Length];
            for (int i = 0; i < g1Bindings.Length; i++)
            {
                uint b = g1Bindings[i];
                e1[i] = new BindGroupLayoutEntry
                {
                    Binding = b,
                    Visibility = ShaderStage.Compute,
                    Buffer = new BufferBindingLayout { Type = GetGroup1BindingType(b) }
                };
            }
            var bgl1Desc = new BindGroupLayoutDescriptor { EntryCount = (uint)g1Bindings.Length, Entries = e1 };
            stage.Bgl1 = _context.Api.DeviceCreateBindGroupLayout(_context.Device, &bgl1Desc);
            if (stage.Bgl1 == null)
            {
                ReleaseComputeStageLayouts(ref stage);
                throw new InvalidOperationException($"Failed to create SparseStrip group-1 bind-group layout for '{entryPoint}'.");
            }
            layouts[1] = stage.Bgl1;
            layoutCount = 2u;
        }

        var plDesc = new PipelineLayoutDescriptor { BindGroupLayoutCount = layoutCount, BindGroupLayouts = layouts };
        stage.PipelineLayout = _context.Api.DeviceCreatePipelineLayout(_context.Device, &plDesc);
        if (stage.PipelineLayout == null)
        {
            ReleaseComputeStageLayouts(ref stage);
            throw new InvalidOperationException($"Failed to create SparseStrip pipeline layout for '{entryPoint}'.");
        }

        stage.Pipeline = _pipelineCache.GetOrCreateComputePipeline(key, _computeModule, entryPoint, stage.PipelineLayout);
        return stage;
    }

    private void ReleaseComputeStageLayouts(ref ComputeStage stage)
    {
        if (stage.PipelineLayout != null)
        {
            _context.Api.PipelineLayoutRelease(stage.PipelineLayout);
            stage.PipelineLayout = null;
        }
        if (stage.Bgl1 != null)
        {
            _context.Api.BindGroupLayoutRelease(stage.Bgl1);
            stage.Bgl1 = null;
        }
        if (stage.Bgl0 != null)
        {
            _context.Api.BindGroupLayoutRelease(stage.Bgl0);
            stage.Bgl0 = null;
        }
        stage.Pipeline = null;
    }

    private void QueueComputeStageLayoutDisposal(ref ComputeStage stage)
    {
        if (stage.PipelineLayout != null)
        {
            _context.QueuePipelineLayoutDisposal((nint)stage.PipelineLayout);
            stage.PipelineLayout = null;
        }
        if (stage.Bgl1 != null)
        {
            _context.QueueBindGroupLayoutDisposal((nint)stage.Bgl1);
            stage.Bgl1 = null;
        }
        if (stage.Bgl0 != null)
        {
            _context.QueueBindGroupLayoutDisposal((nint)stage.Bgl0);
            stage.Bgl0 = null;
        }
        stage.Pipeline = null;
    }

    private void EnsureComputePipelines()
    {
        if (_computeModule != null)
        {
            return;
        }

        _computeModule = _pipelineCache.GetOrCreateShader(
            "SparseStripComputeShader",
            Shaders.SparseStripComputeShader,
            "SparseStripCompute");

        _flattenStage = CreateComputeStage("SS_Flatten", "cs_flatten_paths", [0, 1, 2, 3, 4], []);
        _prepareBinStage = CreateComputeStage("SS_PrepBin", "cs_prepare_bin_dispatch", [0, 4, 5], []);
        _binTilesStage = CreateComputeStage("SS_BinTiles", "cs_bin_tile_segments", [0, 3, 4, 6, 7], []);
        _prepareSortStage = CreateComputeStage("SS_PrepSort", "cs_prepare_sort_dispatch", [0, 4, 5, 9], [7]);
        _padSortStage = CreateComputeStage("SS_PadSort", "cs_pad_sort_entries", [4, 7], []);
        _bitonicLocalStage = CreateComputeStage("SS_BitonicLocal", "cs_bitonic_sort_local", [7], []);
        _bitonicStepStage = CreateComputeStage("SS_BitonicStep", "cs_bitonic_sort_step", [4, 7, 8], []);
        _bitonicMergeLocalStage = CreateComputeStage("SS_BitonicMergeLocal", "cs_bitonic_merge_local", [7, 8], []);
        _scanTilesLocalStage = CreateComputeStage("SS_ScanTilesLocal", "cs_scan_unique_tiles_local", [4, 7], [0, 1]);
        _scanBlocksStage = CreateComputeStage("SS_ScanBlocks", "cs_scan_block_totals", [0, 4, 5], [1]);
        _scatterTilesStage = CreateComputeStage("SS_ScatterTiles", "cs_scatter_active_tiles", [0, 4, 7], [0, 1, 2, 3]);
        _rasterizeTilesStage = CreateComputeStage("SS_RasterTiles", "cs_rasterize_active_tiles", [4, 6, 7], [2, 4]);
        _countRowsStage = CreateComputeStage("SS_CountRows", "cs_count_row_strips", [0, 1, 4], [2, 3]);
        _scanRowsLocalStage = CreateComputeStage("SS_ScanRowsLocal", "cs_scan_row_counts_local", [4], [1, 3]);
        _scanRowBlocksStage = CreateComputeStage("SS_ScanRowBlocks", "cs_scan_row_blocks", [0, 4], [1, 7]);
        _emitStripsStage = CreateComputeStage("SS_EmitStrips", "cs_emit_sparse_strips", [0, 4], [1, 2, 3, 4, 5, 6]);
        _fineCompositeStage = CreateComputeStage("SS_FineComposite", "cs_fine_composite_strips", [0, 1, 4], [5, 6, 8, 9]);
    }

    private void EnsureGpuBuffers(uint viewportWidth, uint viewportHeight, float dpiScale, Vector4 clearColor)
    {
        uint segCount = (uint)_rawSegments.Count;
        uint neededFlat = Math.Max(DefaultMaxFlatLines, NextPowerOfTwo(segCount * 8u));
        uint neededTileSegs = Math.Max(DefaultMaxTileSegments, NextPowerOfTwo(neededFlat * 2u));
        uint neededTiles = Math.Max(DefaultMaxActiveTiles, neededTileSegs);
        uint neededRows = Math.Max(DefaultMaxActiveRows, neededTiles / 2u);
        uint neededStrips = Math.Max(DefaultMaxStrips, neededTiles);
        uint neededAlphaCols = Math.Max(DefaultMaxAlphaCols, neededTiles * 4u);

        bool sortCapacityChanged = _sortStepSpecs.Length == 0 || neededTileSegs > _maxTileSegments;
        _maxFlatLines = Math.Max(_maxFlatLines, neededFlat);
        _maxTileSegments = Math.Max(_maxTileSegments, neededTileSegs);
        _maxActiveTiles = Math.Max(_maxActiveTiles, neededTiles);
        _maxActiveRows = Math.Max(_maxActiveRows, neededRows);
        _maxStrips = Math.Max(_maxStrips, neededStrips);
        _maxAlphaCols = Math.Max(_maxAlphaCols, neededAlphaCols);

        if (sortCapacityChanged)
        {
            BuildSortStepTables(_maxTileSegments);
        }

        uint tileCols = (viewportWidth + 3u) >> 2;
        uint tileRows = (viewportHeight + 3u) >> 2;

        EnsureBuffer(ref _uniformsBuffer, (uint)sizeof(SparseStripUniforms), BufferUsage.Uniform | BufferUsage.CopyDst, "SparseStrip Uniforms");
        _uniformsBuffer!.WriteSingle(new SparseStripUniforms
        {
            ViewportWidth = viewportWidth,
            ViewportHeight = viewportHeight,
            TileCols = tileCols,
            TileRows = tileRows,
            PathCount = (uint)_paths.Count,
            RawSegmentCount = segCount,
            MaxFlatLines = _maxFlatLines,
            MaxTileSegments = _maxTileSegments,
            MaxActiveTiles = _maxActiveTiles,
            MaxActiveRows = _maxActiveRows,
            MaxStrips = _maxStrips,
            MaxAlphaCols = _maxAlphaCols,
            DpiScale = dpiScale,
            ClearR = clearColor.X,
            ClearG = clearColor.Y,
            ClearB = clearColor.Z,
            ClearA = clearColor.W,
            SortStepCount = (uint)_sortStepSpecs.Length
        });

        EnsureCompositeUniforms(viewportWidth, viewportHeight, _maxAlphaCols, dpiScale);

        EnsureBuffer(ref _pathsBuffer, Math.Max(1u, (uint)_paths.Count) * (uint)sizeof(SparsePathDescriptor), BufferUsage.Storage | BufferUsage.CopyDst, "SparseStrip Paths");
        _pathsBuffer!.Write(CollectionsMarshal.AsSpan(_paths));

        EnsureBuffer(ref _rawSegmentsBuffer, Math.Max(1u, segCount) * (uint)sizeof(SparseCurveSegment), BufferUsage.Storage | BufferUsage.CopyDst, "SparseStrip RawSegments");
        _rawSegmentsBuffer!.Write(CollectionsMarshal.AsSpan(_rawSegments));

        EnsureBuffer(ref _gradientStopsBuffer, Math.Max(1u, (uint)_gradientStops.Count) * (uint)sizeof(SparseGradientStop), BufferUsage.Storage | BufferUsage.CopyDst, "SparseStrip GradientStops");
        if (_gradientStops.Count > 0)
        {
            _gradientStopsBuffer!.Write(CollectionsMarshal.AsSpan(_gradientStops));
        }
        else
        {
            _gradientStopsBuffer!.WriteSingle(default(SparseGradientStop));
        }

        EnsureBuffer(ref _flatLinesBuffer, _maxFlatLines * (uint)sizeof(SparseFlatLine), BufferUsage.Storage, "SparseStrip FlatLines");
        EnsureBuffer(ref _countersBuffer, (uint)sizeof(SparseCounters), BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, "SparseStrip Counters");
        _countersBuffer!.WriteSingle(default(SparseCounters));

        uint totalIndirectSlots = SparseStripConstants.IndirectSortStepsBase + (uint)_sortStepSpecs.Length + 4u;
        EnsureBuffer(ref _indirectSlotsBuffer, totalIndirectSlots * (uint)sizeof(SparseDispatchIndirectSlot), BufferUsage.Storage | BufferUsage.Indirect, "SparseStrip IndirectSlots");
        EnsureBuffer(ref _tileSegmentsBuffer, _maxTileSegments * (uint)sizeof(SparseTileSegment), BufferUsage.Storage, "SparseStrip TileSegments");
        EnsureBuffer(ref _sortEntriesBuffer, _maxTileSegments * (uint)sizeof(SparseTileSortEntry), BufferUsage.Storage, "SparseStrip SortEntries");

        uint maxScanBlocks = Math.Max(256u, (_maxTileSegments + 255u) / 256u);
        EnsureBuffer(ref _tileScanMetaBuffer, _maxTileSegments * 8u, BufferUsage.Storage, "SparseStrip ScanMeta");
        EnsureBuffer(ref _blockTotalsBuffer, maxScanBlocks * 8u, BufferUsage.Storage, "SparseStrip BlockTotals");
        EnsureBuffer(ref _activeTilesBuffer, _maxActiveTiles * (uint)sizeof(SparseActiveTile), BufferUsage.Storage, "SparseStrip ActiveTiles");
        EnsureBuffer(ref _activeRowsBuffer, _maxActiveRows * (uint)sizeof(SparseActiveRow), BufferUsage.Storage, "SparseStrip ActiveRows");
        EnsureBuffer(ref _tileLocalAreasBuffer, _maxActiveTiles * 4u * 16u, BufferUsage.Storage, "SparseStrip TileLocalAreas");
        EnsureBuffer(ref _sparseStripsBuffer, _maxStrips * (uint)sizeof(SparseStripRecord), BufferUsage.Storage | BufferUsage.CopyDst, "SparseStrip Strips");
        EnsureBuffer(ref _stripAlphasBuffer, _maxAlphaCols * sizeof(uint), BufferUsage.Storage | BufferUsage.CopyDst, "SparseStrip Alphas");
        EnsureBuffer(ref _drawIndirectBuffer, (uint)sizeof(SparseDrawIndirectArgs), BufferUsage.Storage | BufferUsage.Indirect | BufferUsage.CopyDst | BufferUsage.CopySrc, "SparseStrip DrawIndirect");
        _drawIndirectBuffer!.WriteSingle(new SparseDrawIndirectArgs { VertexCount = 6u, InstanceCount = 0u, FirstVertex = 0u, FirstInstance = 0u });
    }

    private void EnsureCompositeUniforms(uint viewportWidth, uint viewportHeight, uint maxAlphaCols, float dpiScale)
    {
        EnsureBuffer(ref _compositeUniformsBuffer, (uint)sizeof(SparseCompositeUniforms), BufferUsage.Uniform | BufferUsage.CopyDst, "SparseStrip CompositeUniforms");
        _compositeUniformsBuffer!.WriteSingle(new SparseCompositeUniforms
        {
            ViewportWidth = viewportWidth,
            ViewportHeight = viewportHeight,
            MaxAlphaCols = maxAlphaCols,
            DpiScale = dpiScale
        });
    }

    private void BuildSortStepTables(uint maxTileSegments)
    {
        var specs = new List<SparseSortStepSpec>();
        var uniforms = new List<SparseSortStepUniformAligned>();

        for (uint k = 1024u; k <= maxTileSegments; k <<= 1)
        {
            for (uint j = k >> 1; j >= 512u; j >>= 1)
            {
                specs.Add(new SparseSortStepSpec { StageK = k, StepJ = j, IsLocalMerge = 0u });
                uniforms.Add(new SparseSortStepUniformAligned { StageK = k, StepJ = j });
            }
            // Trailing local merge covers j = 256, 128, 64, 32, 16, 8, 4, 2, 1 in one dispatch.
            specs.Add(new SparseSortStepSpec { StageK = k, StepJ = 256u, IsLocalMerge = 1u });
            uniforms.Add(new SparseSortStepUniformAligned { StageK = k, StepJ = 256u });
        }

        _sortStepSpecs = specs.ToArray();
        uint specBytes = Math.Max((uint)sizeof(SparseSortStepSpec), (uint)_sortStepSpecs.Length * (uint)sizeof(SparseSortStepSpec));
        EnsureBuffer(ref _sortStepSpecsBuffer, specBytes, BufferUsage.Storage | BufferUsage.CopyDst, "SparseStrip SortStepSpecs");
        if (_sortStepSpecs.Length > 0)
        {
            _sortStepSpecsBuffer!.Write<SparseSortStepSpec>(_sortStepSpecs);
        }
        else
        {
            _sortStepSpecsBuffer!.WriteSingle(default(SparseSortStepSpec));
        }

        uint uniformBytes = Math.Max(256u, (uint)uniforms.Count * 256u);
        EnsureBuffer(ref _sortStepUniformsBuffer, uniformBytes, BufferUsage.Uniform | BufferUsage.CopyDst, "SparseStrip SortStepUniforms");
        if (uniforms.Count > 0)
        {
            _sortStepUniformsBuffer!.Write(CollectionsMarshal.AsSpan(uniforms));
        }
        else
        {
            _sortStepUniformsBuffer!.WriteSingle(default(SparseSortStepUniformAligned));
        }
    }

    private BindGroup* CreateComputeBindGroup0(BindGroupLayout* layout, ReadOnlySpan<uint> bindings)
    {
        var entries = stackalloc BindGroupEntry[bindings.Length];
        for (int i = 0; i < bindings.Length; i++)
        {
            uint b = bindings[i];
            GpuBuffer buf = b switch
            {
                0u => _uniformsBuffer!,
                1u => _pathsBuffer!,
                2u => _rawSegmentsBuffer!,
                3u => _flatLinesBuffer!,
                4u => _countersBuffer!,
                5u => _indirectSlotsBuffer!,
                6u => _tileSegmentsBuffer!,
                7u => _sortEntriesBuffer!,
                8u => _sortStepUniformsBuffer!,
                9u => _sortStepSpecsBuffer!,
                _ => throw new ArgumentOutOfRangeException(nameof(bindings))
            };
            entries[i] = new BindGroupEntry
            {
                Binding = b,
                Buffer = buf.BufferPtr,
                Offset = 0,
                Size = b == 8u ? 16ul : buf.Size
            };
        }
        var desc = new BindGroupDescriptor { Layout = layout, EntryCount = (uint)bindings.Length, Entries = entries };
        BindGroup* bg = _context.Api.DeviceCreateBindGroup(_context.Device, &desc);
        if (bg == null)
        {
            throw new InvalidOperationException("Failed to create SparseStrip compute group-0 bind group.");
        }
        return bg;
    }

    private BindGroup* CreateComputeBindGroup1(BindGroupLayout* layout, ReadOnlySpan<uint> bindings)
    {
        var entries = stackalloc BindGroupEntry[bindings.Length];
        for (int i = 0; i < bindings.Length; i++)
        {
            uint b = bindings[i];
            GpuBuffer buf = b switch
            {
                0u => _tileScanMetaBuffer!,
                1u => _blockTotalsBuffer!,
                2u => _activeTilesBuffer!,
                3u => _activeRowsBuffer!,
                4u => _tileLocalAreasBuffer!,
                5u => _sparseStripsBuffer!,
                6u => _stripAlphasBuffer!,
                7u => _drawIndirectBuffer!,
                8u => _gradientStopsBuffer!,
                9u => _computePixelsBuffer!,
                _ => throw new ArgumentOutOfRangeException(nameof(bindings))
            };
            entries[i] = new BindGroupEntry { Binding = b, Buffer = buf.BufferPtr, Offset = 0, Size = buf.Size };
        }
        var desc = new BindGroupDescriptor { Layout = layout, EntryCount = (uint)bindings.Length, Entries = entries };
        BindGroup* bg = _context.Api.DeviceCreateBindGroup(_context.Device, &desc);
        if (bg == null)
        {
            throw new InvalidOperationException("Failed to create SparseStrip compute group-1 bind group.");
        }
        return bg;
    }

    private void ReleaseBindGroup(BindGroup* bg)
    {
        if (bg != null)
        {
            _retainedFrameBindGroups.Add((nint)bg);
        }
    }

    private void EnsureBuffer(ref GpuBuffer? buffer, uint requiredBytes, BufferUsage usage, string label)
    {
        uint minBytes = Math.Max(16u, requiredBytes);
        if (buffer != null && buffer.Size >= minBytes)
        {
            return;
        }
        buffer?.Dispose();
        buffer = new GpuBuffer(_context, minBytes, usage, label);
    }

    private static uint NextPowerOfTwo(uint value)
    {
        uint p = 512u;
        while (p < value && p < (1u << 24))
        {
            p <<= 1;
        }
        return p;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        ReleaseRetainedFrameBindGroups();
        _uniformsBuffer?.Dispose();
        _compositeUniformsBuffer?.Dispose();
        _pathsBuffer?.Dispose();
        _rawSegmentsBuffer?.Dispose();
        _flatLinesBuffer?.Dispose();
        _countersBuffer?.Dispose();
        _indirectSlotsBuffer?.Dispose();
        _tileSegmentsBuffer?.Dispose();
        _sortEntriesBuffer?.Dispose();
        _sortStepUniformsBuffer?.Dispose();
        _sortStepSpecsBuffer?.Dispose();
        _tileScanMetaBuffer?.Dispose();
        _blockTotalsBuffer?.Dispose();
        _activeTilesBuffer?.Dispose();
        _activeRowsBuffer?.Dispose();
        _tileLocalAreasBuffer?.Dispose();
        _sparseStripsBuffer?.Dispose();
        _stripAlphasBuffer?.Dispose();
        _drawIndirectBuffer?.Dispose();
        _gradientStopsBuffer?.Dispose();
        _computePixelsBuffer?.Dispose();

        _pipelineCache.Dispose();

        ReleaseComputeStageLayouts(ref _flattenStage);
        ReleaseComputeStageLayouts(ref _prepareBinStage);
        ReleaseComputeStageLayouts(ref _binTilesStage);
        ReleaseComputeStageLayouts(ref _prepareSortStage);
        ReleaseComputeStageLayouts(ref _padSortStage);
        ReleaseComputeStageLayouts(ref _bitonicLocalStage);
        ReleaseComputeStageLayouts(ref _bitonicStepStage);
        ReleaseComputeStageLayouts(ref _bitonicMergeLocalStage);
        ReleaseComputeStageLayouts(ref _scanTilesLocalStage);
        ReleaseComputeStageLayouts(ref _scanBlocksStage);
        ReleaseComputeStageLayouts(ref _scatterTilesStage);
        ReleaseComputeStageLayouts(ref _rasterizeTilesStage);
        ReleaseComputeStageLayouts(ref _countRowsStage);
        ReleaseComputeStageLayouts(ref _scanRowsLocalStage);
        ReleaseComputeStageLayouts(ref _scanRowBlocksStage);
        ReleaseComputeStageLayouts(ref _emitStripsStage);
        ReleaseComputeStageLayouts(ref _fineCompositeStage);

        if (_compositePipelineLayout != null)
        {
            _context.Api.PipelineLayoutRelease(_compositePipelineLayout);
            _compositePipelineLayout = null;
        }
        if (_compositeBindGroupLayout != null)
        {
            _context.Api.BindGroupLayoutRelease(_compositeBindGroupLayout);
            _compositeBindGroupLayout = null;
        }

        GC.SuppressFinalize(this);
    }

    ~SparseStripVectorEngine()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _uniformsBuffer?.DisposeFromFinalizer();
        _compositeUniformsBuffer?.DisposeFromFinalizer();
        _pathsBuffer?.DisposeFromFinalizer();
        _rawSegmentsBuffer?.DisposeFromFinalizer();
        _flatLinesBuffer?.DisposeFromFinalizer();
        _countersBuffer?.DisposeFromFinalizer();
        _indirectSlotsBuffer?.DisposeFromFinalizer();
        _tileSegmentsBuffer?.DisposeFromFinalizer();
        _sortEntriesBuffer?.DisposeFromFinalizer();
        _sortStepUniformsBuffer?.DisposeFromFinalizer();
        _sortStepSpecsBuffer?.DisposeFromFinalizer();
        _tileScanMetaBuffer?.DisposeFromFinalizer();
        _blockTotalsBuffer?.DisposeFromFinalizer();
        _activeTilesBuffer?.DisposeFromFinalizer();
        _activeRowsBuffer?.DisposeFromFinalizer();
        _tileLocalAreasBuffer?.DisposeFromFinalizer();
        _sparseStripsBuffer?.DisposeFromFinalizer();
        _stripAlphasBuffer?.DisposeFromFinalizer();
        _drawIndirectBuffer?.DisposeFromFinalizer();
        _gradientStopsBuffer?.DisposeFromFinalizer();
        _computePixelsBuffer?.DisposeFromFinalizer();

        try
        {
            if (!_context.IsDisposed)
            {
                for (int i = 0; i < _retainedFrameBindGroups.Count; i++)
                {
                    if (_retainedFrameBindGroups[i] != 0)
                    {
                        _context.QueueBindGroupDisposal(_retainedFrameBindGroups[i]);
                    }
                }
                _retainedFrameBindGroups.Clear();
                QueueComputeStageLayoutDisposal(ref _flattenStage);
                QueueComputeStageLayoutDisposal(ref _prepareBinStage);
                QueueComputeStageLayoutDisposal(ref _binTilesStage);
                QueueComputeStageLayoutDisposal(ref _prepareSortStage);
                QueueComputeStageLayoutDisposal(ref _padSortStage);
                QueueComputeStageLayoutDisposal(ref _bitonicLocalStage);
                QueueComputeStageLayoutDisposal(ref _bitonicStepStage);
                QueueComputeStageLayoutDisposal(ref _bitonicMergeLocalStage);
                QueueComputeStageLayoutDisposal(ref _scanTilesLocalStage);
                QueueComputeStageLayoutDisposal(ref _scanBlocksStage);
                QueueComputeStageLayoutDisposal(ref _scatterTilesStage);
                QueueComputeStageLayoutDisposal(ref _rasterizeTilesStage);
                QueueComputeStageLayoutDisposal(ref _countRowsStage);
                QueueComputeStageLayoutDisposal(ref _scanRowsLocalStage);
                QueueComputeStageLayoutDisposal(ref _scanRowBlocksStage);
                QueueComputeStageLayoutDisposal(ref _emitStripsStage);
                QueueComputeStageLayoutDisposal(ref _fineCompositeStage);
                if (_compositePipelineLayout != null)
                {
                    _context.QueuePipelineLayoutDisposal((nint)_compositePipelineLayout);
                    _compositePipelineLayout = null;
                }
                if (_compositeBindGroupLayout != null)
                {
                    _context.QueueBindGroupLayoutDisposal((nint)_compositeBindGroupLayout);
                    _compositeBindGroupLayout = null;
                }
                _context.QueuePipelineCacheDisposal(_pipelineCache);
            }
        }
        catch { }
    }
}

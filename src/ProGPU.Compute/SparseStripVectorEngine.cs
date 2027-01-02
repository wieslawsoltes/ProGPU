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

    private ShaderModule* _computeModule;
    private ShaderModule* _compositeModule;

    private ComputePipeline* _flattenPipeline;
    private ComputePipeline* _prepareBinPipeline;
    private ComputePipeline* _binTilesPipeline;
    private ComputePipeline* _prepareSortPipeline;
    private ComputePipeline* _padSortPipeline;
    private ComputePipeline* _bitonicLocalPipeline;
    private ComputePipeline* _bitonicStepPipeline;
    private ComputePipeline* _bitonicMergeLocalPipeline;
    private ComputePipeline* _scanTilesLocalPipeline;
    private ComputePipeline* _scanBlocksPipeline;
    private ComputePipeline* _scatterTilesPipeline;
    private ComputePipeline* _rasterizeTilesPipeline;
    private ComputePipeline* _countRowsPipeline;
    private ComputePipeline* _scanRowsLocalPipeline;
    private ComputePipeline* _scanRowBlocksPipeline;
    private ComputePipeline* _emitStripsPipeline;
    private ComputePipeline* _fineCompositePipeline;

    private BindGroupLayout* _bitonicStepLayout;
    private PipelineLayout* _bitonicStepPipelineLayout;
    private BindGroupLayout* _bitonicMergeLayout;
    private PipelineLayout* _bitonicMergePipelineLayout;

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
        BindGroup* flattenBg0 = CreateAutoComputeBindGroup0(_flattenPipeline, [0, 1, 2, 3, 4]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _flattenPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, flattenBg0, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroups(pass, ((uint)_rawSegments.Count + 63u) / 64u, 1u, 1u);

        // Stage 1b: Prepare indirect dispatch for binning
        BindGroup* prepBinBg0 = CreateAutoComputeBindGroup0(_prepareBinPipeline, [0, 4, 5]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _prepareBinPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, prepBinBg0, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroups(pass, 1u, 1u, 1u);

        // Stage 2: 4x4 tile clipping & binning (indirect)
        BindGroup* binBg0 = CreateAutoComputeBindGroup0(_binTilesPipeline, [0, 3, 4, 6, 7]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _binTilesPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, binBg0, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer!.BufferPtr, SparseStripConstants.IndirectBin * 16ul);

        // Stage 2b: Prepare sort + scan indirect dispatch args
        BindGroup* prepSortBg0 = CreateAutoComputeBindGroup0(_prepareSortPipeline, [0, 4, 5, 9]);
        BindGroup* prepSortBg1 = CreateAutoComputeBindGroup1(_prepareSortPipeline, [7]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _prepareSortPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, prepSortBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, prepSortBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroups(pass, 1u, 1u, 1u);

        // Stage 3a: Pad trailing sort slots to power of two
        BindGroup* padBg0 = CreateAutoComputeBindGroup0(_padSortPipeline, [4, 7]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _padSortPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, padBg0, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectPad * 16ul);

        // Stage 3b: Workgroup-local bitonic sort (k = 2..512)
        BindGroup* sortLocalBg0 = CreateAutoComputeBindGroup0(_bitonicLocalPipeline, [7]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _bitonicLocalPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, sortLocalBg0, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectSortLocal * 16ul);

        // Stage 3c: Outer bitonic stages (k = 1024..maxTileSegments) using dynamic uniform offsets
        BindGroup* stepBg0 = CreateBitonicStepBindGroup();
        BindGroup* mergeBg0 = CreateBitonicMergeBindGroup();
        for (int s = 0; s < _sortStepSpecs.Length; s++)
        {
            uint dynOffset = (uint)s * 256u;
            ulong indirectOffset = (SparseStripConstants.IndirectSortStepsBase + (uint)s) * 16ul;
            if (_sortStepSpecs[s].IsLocalMerge != 0u)
            {
                _context.Api.ComputePassEncoderSetPipeline(pass, _bitonicMergeLocalPipeline);
                _context.Api.ComputePassEncoderSetBindGroup(pass, 0, mergeBg0, 1, &dynOffset);
            }
            else
            {
                _context.Api.ComputePassEncoderSetPipeline(pass, _bitonicStepPipeline);
                _context.Api.ComputePassEncoderSetBindGroup(pass, 0, stepBg0, 1, &dynOffset);
            }
            _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(pass, _indirectSlotsBuffer.BufferPtr, indirectOffset);
        }

        // Stage 4a: Local prefix scan of unique active tiles & active rows
        BindGroup* scanTilesBg0 = CreateAutoComputeBindGroup0(_scanTilesLocalPipeline, [4, 7]);
        BindGroup* scanTilesBg1 = CreateAutoComputeBindGroup1(_scanTilesLocalPipeline, [0, 1]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _scanTilesLocalPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, scanTilesBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, scanTilesBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectScanTilesLocal * 16ul);

        // Stage 4b: Global block-totals scan (single-workgroup direct dispatch avoids
        // conflicting INDIRECT + STORAGE_READ_WRITE usage on _indirectSlotsBuffer).
        BindGroup* scanBlocksBg0 = CreateAutoComputeBindGroup0(_scanBlocksPipeline, [0, 4, 5]);
        BindGroup* scanBlocksBg1 = CreateAutoComputeBindGroup1(_scanBlocksPipeline, [1]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _scanBlocksPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, scanBlocksBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, scanBlocksBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroups(pass, 1u, 1u, 1u);

        // Stage 4c: Scatter sorted active tiles & rows
        BindGroup* scatterBg0 = CreateAutoComputeBindGroup0(_scatterTilesPipeline, [0, 4, 7]);
        BindGroup* scatterBg1 = CreateAutoComputeBindGroup1(_scatterTilesPipeline, [0, 1, 2, 3]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _scatterTilesPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, scatterBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, scatterBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectScatterTiles * 16ul);

        // Stage 4d: Exact Green's Theorem 4x4 analytical tile rasterization
        BindGroup* rasterBg0 = CreateAutoComputeBindGroup0(_rasterizeTilesPipeline, [4, 6, 7]);
        BindGroup* rasterBg1 = CreateAutoComputeBindGroup1(_rasterizeTilesPipeline, [2, 4]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _rasterizeTilesPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, rasterBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, rasterBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectRasterizeTiles * 16ul);

        // Stage 4e: Count strips & alpha columns per active row
        BindGroup* countRowsBg0 = CreateAutoComputeBindGroup0(_countRowsPipeline, [0, 1, 4]);
        BindGroup* countRowsBg1 = CreateAutoComputeBindGroup1(_countRowsPipeline, [2, 3]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _countRowsPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, countRowsBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, countRowsBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectCountRows * 16ul);

        // Stage 4f: Scan row strip & alpha offsets
        BindGroup* scanRowsBg0 = CreateAutoComputeBindGroup0(_scanRowsLocalPipeline, [4]);
        BindGroup* scanRowsBg1 = CreateAutoComputeBindGroup1(_scanRowsLocalPipeline, [1, 3]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _scanRowsLocalPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, scanRowsBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, scanRowsBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
            pass, _indirectSlotsBuffer.BufferPtr, SparseStripConstants.IndirectScanRowsLocal * 16ul);

        BindGroup* scanRowBlocksBg0 = CreateAutoComputeBindGroup0(_scanRowBlocksPipeline, [0, 4]);
        BindGroup* scanRowBlocksBg1 = CreateAutoComputeBindGroup1(_scanRowBlocksPipeline, [1, 7]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _scanRowBlocksPipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, scanRowBlocksBg0, 0, null);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 1, scanRowBlocksBg1, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroups(pass, 1u, 1u, 1u);

        // Stage 4g: Emit coalesced painter-ordered sparse strips and packed alpha columns
        BindGroup* emitBg0 = CreateAutoComputeBindGroup0(_emitStripsPipeline, [0, 4]);
        BindGroup* emitBg1 = CreateAutoComputeBindGroup1(_emitStripsPipeline, [1, 2, 3, 4, 5, 6]);
        _context.Api.ComputePassEncoderSetPipeline(pass, _emitStripsPipeline);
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
            sourceAlphaMode: GpuTextureAlphaMode.Premultiplied);

        var entries = stackalloc BindGroupEntry[5];
        entries[0] = new BindGroupEntry { Binding = 0, Buffer = _compositeUniformsBuffer.BufferPtr, Offset = 0, Size = _compositeUniformsBuffer.Size };
        entries[1] = new BindGroupEntry { Binding = 1, Buffer = _pathsBuffer!.BufferPtr, Offset = 0, Size = _pathsBuffer.Size };
        entries[2] = new BindGroupEntry { Binding = 2, Buffer = _sparseStripsBuffer.BufferPtr, Offset = 0, Size = _sparseStripsBuffer.Size };
        entries[3] = new BindGroupEntry { Binding = 3, Buffer = _stripAlphasBuffer!.BufferPtr, Offset = 0, Size = _stripAlphasBuffer.Size };
        entries[4] = new BindGroupEntry { Binding = 4, Buffer = _gradientStopsBuffer!.BufferPtr, Offset = 0, Size = _gradientStopsBuffer.Size };

        BindGroupLayout* layout = _context.Api.RenderPipelineGetBindGroupLayout(pipeline, 0);
        var bgDesc = new BindGroupDescriptor { Layout = layout, EntryCount = 5, Entries = entries };
        BindGroup* bindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &bgDesc);
        _context.Api.BindGroupLayoutRelease(layout);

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

                BindGroup* compBg0 = CreateAutoComputeBindGroup0(_fineCompositePipeline, [0, 1, 4]);
                BindGroup* compBg1 = CreateAutoComputeBindGroup1(_fineCompositePipeline, [5, 6, 8, 9]);
                var passDesc = new ComputePassDescriptor();
                ComputePassEncoder* pass = _context.Api.CommandEncoderBeginComputePass(encoder, &passDesc);
                _context.Api.ComputePassEncoderSetPipeline(pass, _fineCompositePipeline);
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

        _flattenPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_Flatten", _computeModule, "cs_flatten_paths");
        _prepareBinPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_PrepBin", _computeModule, "cs_prepare_bin_dispatch");
        _binTilesPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_BinTiles", _computeModule, "cs_bin_tile_segments");
        _prepareSortPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_PrepSort", _computeModule, "cs_prepare_sort_dispatch");
        _padSortPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_PadSort", _computeModule, "cs_pad_sort_entries");
        _bitonicLocalPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_BitonicLocal", _computeModule, "cs_bitonic_sort_local");
        _scanTilesLocalPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_ScanTilesLocal", _computeModule, "cs_scan_unique_tiles_local");
        _scanBlocksPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_ScanBlocks", _computeModule, "cs_scan_block_totals");
        _scatterTilesPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_ScatterTiles", _computeModule, "cs_scatter_active_tiles");
        _rasterizeTilesPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_RasterTiles", _computeModule, "cs_rasterize_active_tiles");
        _countRowsPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_CountRows", _computeModule, "cs_count_row_strips");
        _scanRowsLocalPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_ScanRowsLocal", _computeModule, "cs_scan_row_counts_local");
        _scanRowBlocksPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_ScanRowBlocks", _computeModule, "cs_scan_row_blocks");
        _emitStripsPipeline = _pipelineCache.GetOrCreateComputePipeline("SS_EmitStrips", _computeModule, "cs_emit_sparse_strips");
        _fineCompositePipeline = _pipelineCache.GetOrCreateComputePipeline("SS_FineComposite", _computeModule, "cs_fine_composite_strips");

        // Explicit dynamic-offset layouts for outer bitonic sort & local merge pipelines.
        var stepEntries = stackalloc BindGroupLayoutEntry[3];
        stepEntries[0] = new BindGroupLayoutEntry
        {
            Binding = 4,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.Storage }
        };
        stepEntries[1] = new BindGroupLayoutEntry
        {
            Binding = 7,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.Storage }
        };
        stepEntries[2] = new BindGroupLayoutEntry
        {
            Binding = 8,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.Uniform, HasDynamicOffset = true, MinBindingSize = 16 }
        };
        var stepBglDesc = new BindGroupLayoutDescriptor { EntryCount = 3, Entries = stepEntries };
        _bitonicStepLayout = _context.Api.DeviceCreateBindGroupLayout(_context.Device, &stepBglDesc);
        BindGroupLayout* stepBgl = _bitonicStepLayout;
        var stepPlDesc = new PipelineLayoutDescriptor { BindGroupLayoutCount = 1, BindGroupLayouts = &stepBgl };
        _bitonicStepPipelineLayout = _context.Api.DeviceCreatePipelineLayout(_context.Device, &stepPlDesc);
        _bitonicStepPipeline = _pipelineCache.GetOrCreateComputePipeline(
            "SS_BitonicStep", _computeModule, "cs_bitonic_sort_step", _bitonicStepPipelineLayout);

        var mergeEntries = stackalloc BindGroupLayoutEntry[2];
        mergeEntries[0] = new BindGroupLayoutEntry
        {
            Binding = 7,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.Storage }
        };
        mergeEntries[1] = new BindGroupLayoutEntry
        {
            Binding = 8,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.Uniform, HasDynamicOffset = true, MinBindingSize = 16 }
        };
        var mergeBglDesc = new BindGroupLayoutDescriptor { EntryCount = 2, Entries = mergeEntries };
        _bitonicMergeLayout = _context.Api.DeviceCreateBindGroupLayout(_context.Device, &mergeBglDesc);
        BindGroupLayout* mergeBgl = _bitonicMergeLayout;
        var mergePlDesc = new PipelineLayoutDescriptor { BindGroupLayoutCount = 1, BindGroupLayouts = &mergeBgl };
        _bitonicMergePipelineLayout = _context.Api.DeviceCreatePipelineLayout(_context.Device, &mergePlDesc);
        _bitonicMergeLocalPipeline = _pipelineCache.GetOrCreateComputePipeline(
            "SS_BitonicMergeLocal", _computeModule, "cs_bitonic_merge_local", _bitonicMergePipelineLayout);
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

    private BindGroup* CreateAutoComputeBindGroup0(ComputePipeline* pipeline, ReadOnlySpan<uint> bindings)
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
                9u => _sortStepSpecsBuffer!,
                _ => throw new ArgumentOutOfRangeException(nameof(bindings))
            };
            entries[i] = new BindGroupEntry { Binding = b, Buffer = buf.BufferPtr, Offset = 0, Size = buf.Size };
        }
        BindGroupLayout* layout = _context.Api.ComputePipelineGetBindGroupLayout(pipeline, 0);
        var desc = new BindGroupDescriptor { Layout = layout, EntryCount = (uint)bindings.Length, Entries = entries };
        BindGroup* bg = _context.Api.DeviceCreateBindGroup(_context.Device, &desc);
        _context.Api.BindGroupLayoutRelease(layout);
        return bg;
    }

    private BindGroup* CreateAutoComputeBindGroup1(ComputePipeline* pipeline, ReadOnlySpan<uint> bindings)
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
        BindGroupLayout* layout = _context.Api.ComputePipelineGetBindGroupLayout(pipeline, 1);
        var desc = new BindGroupDescriptor { Layout = layout, EntryCount = (uint)bindings.Length, Entries = entries };
        BindGroup* bg = _context.Api.DeviceCreateBindGroup(_context.Device, &desc);
        _context.Api.BindGroupLayoutRelease(layout);
        return bg;
    }

    private BindGroup* CreateBitonicStepBindGroup()
    {
        var entries = stackalloc BindGroupEntry[3];
        entries[0] = new BindGroupEntry { Binding = 4, Buffer = _countersBuffer!.BufferPtr, Offset = 0, Size = _countersBuffer.Size };
        entries[1] = new BindGroupEntry { Binding = 7, Buffer = _sortEntriesBuffer!.BufferPtr, Offset = 0, Size = _sortEntriesBuffer.Size };
        entries[2] = new BindGroupEntry { Binding = 8, Buffer = _sortStepUniformsBuffer!.BufferPtr, Offset = 0, Size = 16 };
        var desc = new BindGroupDescriptor { Layout = _bitonicStepLayout, EntryCount = 3, Entries = entries };
        return _context.Api.DeviceCreateBindGroup(_context.Device, &desc);
    }

    private BindGroup* CreateBitonicMergeBindGroup()
    {
        var entries = stackalloc BindGroupEntry[2];
        entries[0] = new BindGroupEntry { Binding = 7, Buffer = _sortEntriesBuffer!.BufferPtr, Offset = 0, Size = _sortEntriesBuffer.Size };
        entries[1] = new BindGroupEntry { Binding = 8, Buffer = _sortStepUniformsBuffer!.BufferPtr, Offset = 0, Size = 16 };
        var desc = new BindGroupDescriptor { Layout = _bitonicMergeLayout, EntryCount = 2, Entries = entries };
        return _context.Api.DeviceCreateBindGroup(_context.Device, &desc);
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

        if (_bitonicStepPipelineLayout != null)
        {
            _context.Api.PipelineLayoutRelease(_bitonicStepPipelineLayout);
            _bitonicStepPipelineLayout = null;
        }
        if (_bitonicStepLayout != null)
        {
            _context.Api.BindGroupLayoutRelease(_bitonicStepLayout);
            _bitonicStepLayout = null;
        }
        if (_bitonicMergePipelineLayout != null)
        {
            _context.Api.PipelineLayoutRelease(_bitonicMergePipelineLayout);
            _bitonicMergePipelineLayout = null;
        }
        if (_bitonicMergeLayout != null)
        {
            _context.Api.BindGroupLayoutRelease(_bitonicMergeLayout);
            _bitonicMergeLayout = null;
        }

        _pipelineCache.Dispose();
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
                if (_bitonicStepPipelineLayout != null)
                {
                    _context.QueuePipelineLayoutDisposal((nint)_bitonicStepPipelineLayout);
                    _bitonicStepPipelineLayout = null;
                }
                if (_bitonicStepLayout != null)
                {
                    _context.QueueBindGroupLayoutDisposal((nint)_bitonicStepLayout);
                    _bitonicStepLayout = null;
                }
                if (_bitonicMergePipelineLayout != null)
                {
                    _context.QueuePipelineLayoutDisposal((nint)_bitonicMergePipelineLayout);
                    _bitonicMergePipelineLayout = null;
                }
                if (_bitonicMergeLayout != null)
                {
                    _context.QueueBindGroupLayoutDisposal((nint)_bitonicMergeLayout);
                    _bitonicMergeLayout = null;
                }
                _context.QueuePipelineCacheDisposal(_pipelineCache);
            }
        }
        catch { }
    }
}

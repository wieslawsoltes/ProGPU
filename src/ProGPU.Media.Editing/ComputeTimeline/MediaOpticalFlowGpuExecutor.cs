using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using Silk.NET.WebGPU;

namespace ProGPU.Media.Editing;

/// <summary>
/// Multi-scale GPU compute optical-flow motion estimator, edge-aware bilateral
/// flow smoother, and occlusion-aware bidirectional frame synthesizer.
/// </summary>
/// <remarks>
/// Pyramid and flow textures are allocated once per resolution and reused across
/// frames. Consecutive sub-frames sharing the same bracketing source frame pair
/// (for example slow-motion retiming at 0.25x) reuse the cached GPU flow field
/// without recomputing the pyramid estimation passes.
/// </remarks>
public sealed unsafe class MediaOpticalFlowGpuExecutor : IDisposable
{
    private const int MaxPyramidLevels = 5;
    private const uint DownsampleWorkgroup = 16;
    private const uint EstimateWorkgroup = 8;
    private const uint SmoothWorkgroup = 16;
    private const uint WarpWorkgroup = 16;

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct EstimateUniforms
    {
        [FieldOffset(0)] public uint SearchRadius;
        [FieldOffset(4)] public uint PatchRadius;
        [FieldOffset(8)] public uint UseCoarsePrior;
        [FieldOffset(12)] public uint Reserved0;
        [FieldOffset(16)] public float GradientWeight;
        [FieldOffset(20)] public float RegularizationWeight;
        [FieldOffset(24)] public float MaxDisplacement;
        [FieldOffset(28)] public float Reserved1;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct SmoothUniforms
    {
        [FieldOffset(0)] public uint KernelRadius;
        [FieldOffset(4)] public uint Reserved0;
        [FieldOffset(8)] public uint Reserved1;
        [FieldOffset(12)] public uint Reserved2;
        [FieldOffset(16)] public float SpatialSigma;
        [FieldOffset(20)] public float RangeSigma;
        [FieldOffset(24)] public float FlowSigma;
        [FieldOffset(28)] public float Reserved3;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct WarpUniforms
    {
        [FieldOffset(0)] public float BlendAlpha;
        [FieldOffset(4)] public float OcclusionThreshold;
        [FieldOffset(8)] public float FlowScale;
        [FieldOffset(12)] public float VisualizeMaxMag;
        [FieldOffset(16)] public uint Mode;
        [FieldOffset(20)] public uint Reserved0;
        [FieldOffset(24)] public uint Reserved1;
        [FieldOffset(28)] public uint Reserved2;
    }

    private readonly record struct FlowCacheKey(
        ulong PrevTextureId,
        uint PrevGeneration,
        ulong PrevContentToken,
        ulong NextTextureId,
        uint NextGeneration,
        ulong NextContentToken,
        OpticalFlowQualitySettings Quality);

    private readonly WgpuContext _context;
    private readonly RenderPipelineCache _pipelineCache;
    private readonly WgpuBindGroupLayoutLease _downsampleBgl;
    private readonly WgpuPipelineLayoutLease _downsamplePl;
    private readonly WgpuBindGroupLayoutLease _estimateBgl;
    private readonly WgpuPipelineLayoutLease _estimatePl;
    private readonly WgpuBindGroupLayoutLease _smoothBgl;
    private readonly WgpuPipelineLayoutLease _smoothPl;
    private readonly WgpuBindGroupLayoutLease _warpBgl;
    private readonly WgpuPipelineLayoutLease _warpPl;
    private readonly ComputePipeline* _lumaLevel0Pipeline;
    private readonly ComputePipeline* _downsamplePipeline;
    private readonly ComputePipeline* _estimatePipeline;
    private readonly ComputePipeline* _smoothPipeline;
    private readonly ComputePipeline* _warpPipeline;
    private readonly GpuBuffer[] _estimateUniforms = new GpuBuffer[MaxPyramidLevels];
    private readonly GpuBuffer _smoothUniform;
    private readonly GpuBuffer _warpUniform;
    private readonly GpuTexture _dummyFlowTexture;

    private uint _allocatedWidth;
    private uint _allocatedHeight;
    private int _allocatedLevels;
    private GpuTexture[] _prevPyramid = [];
    private GpuTexture[] _nextPyramid = [];
    private GpuTexture[] _flowPyramid = [];
    private GpuTexture? _smoothedFlow;
    private FlowCacheKey? _cachedFlowKey;
    private bool _disposed;

    public MediaOpticalFlowGpuExecutor(WgpuContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            _pipelineCache = new RenderPipelineCache(_context);

            _downsampleBgl = CreateDownsampleBgl(_context);
            _downsamplePl = CreatePipelineLayout(_context, "OpticalFlowDownsamplePl", _downsampleBgl.Handle);
            ShaderModule* downsampleShader = _pipelineCache.GetOrCreateShader(
                "ProGPU.Media.Editing.OpticalFlowDownsample",
                MediaComputeShaders.OpticalFlowDownsample,
                "MediaOpticalFlowDownsampleShader");
            _lumaLevel0Pipeline = _pipelineCache.GetOrCreateComputePipeline(
                "ProGPU.Media.Editing.OpticalFlow.LumaLevel0",
                downsampleShader,
                "cs_luma_level0",
                _downsamplePl.Handle);
            _downsamplePipeline = _pipelineCache.GetOrCreateComputePipeline(
                "ProGPU.Media.Editing.OpticalFlow.Downsample",
                downsampleShader,
                "cs_downsample",
                _downsamplePl.Handle);

            _estimateBgl = CreateEstimateBgl(_context);
            _estimatePl = CreatePipelineLayout(_context, "OpticalFlowEstimatePl", _estimateBgl.Handle);
            ShaderModule* estimateShader = _pipelineCache.GetOrCreateShader(
                "ProGPU.Media.Editing.OpticalFlowEstimate",
                MediaComputeShaders.OpticalFlowEstimate,
                "MediaOpticalFlowEstimateShader");
            _estimatePipeline = _pipelineCache.GetOrCreateComputePipeline(
                "ProGPU.Media.Editing.OpticalFlow.Estimate",
                estimateShader,
                "cs_main",
                _estimatePl.Handle);

            _smoothBgl = CreateSmoothBgl(_context);
            _smoothPl = CreatePipelineLayout(_context, "OpticalFlowSmoothPl", _smoothBgl.Handle);
            ShaderModule* smoothShader = _pipelineCache.GetOrCreateShader(
                "ProGPU.Media.Editing.OpticalFlowSmooth",
                MediaComputeShaders.OpticalFlowSmooth,
                "MediaOpticalFlowSmoothShader");
            _smoothPipeline = _pipelineCache.GetOrCreateComputePipeline(
                "ProGPU.Media.Editing.OpticalFlow.Smooth",
                smoothShader,
                "cs_main",
                _smoothPl.Handle);

            _warpBgl = CreateWarpBgl(_context);
            _warpPl = CreatePipelineLayout(_context, "OpticalFlowWarpPl", _warpBgl.Handle);
            ShaderModule* warpShader = _pipelineCache.GetOrCreateShader(
                "ProGPU.Media.Editing.OpticalFlowWarp",
                MediaComputeShaders.OpticalFlowWarp,
                "MediaOpticalFlowWarpShader");
            _warpPipeline = _pipelineCache.GetOrCreateComputePipeline(
                "ProGPU.Media.Editing.OpticalFlow.Warp",
                warpShader,
                "cs_main",
                _warpPl.Handle);

            for (int level = 0; level < MaxPyramidLevels; level++)
            {
                _estimateUniforms[level] = new GpuBuffer(
                    _context,
                    32,
                    BufferUsage.Uniform | BufferUsage.CopyDst,
                    $"OpticalFlow Estimate Uniform L{level}");
            }
            _smoothUniform = new GpuBuffer(
                _context,
                32,
                BufferUsage.Uniform | BufferUsage.CopyDst,
                "OpticalFlow Smooth Uniform");
            _warpUniform = new GpuBuffer(
                _context,
                32,
                BufferUsage.Uniform | BufferUsage.CopyDst,
                "OpticalFlow Warp Uniform");
            _dummyFlowTexture = new GpuTexture(
                _context,
                1,
                1,
                TextureFormat.Rgba16float,
                TextureUsage.TextureBinding | TextureUsage.CopyDst,
                "OpticalFlow Dummy Flow");
            ushort[] zeros = [0, 0, 0, 0];
            _dummyFlowTexture.WritePixels<ushort>(zeros);
        }
    }

    public int FlowEstimationCount { get; private set; }

    public int FlowCacheHitCount { get; private set; }

    /// <summary>
    /// Clears the cached bidirectional optical-flow field key so the next call
    /// re-estimates flow even if texture handles and generations are reused.
    /// </summary>
    public void InvalidateCache()
    {
        lock (_context.RenderLock)
        {
            _cachedFlowKey = null;
        }
    }

    /// <summary>
    /// Computes (or reuses cached) dense bidirectional optical flow between
    /// <paramref name="prevFrame"/> and <paramref name="nextFrame"/>, returning
    /// the executor-owned RGBA16F flow texture (.xy = forward, .zw = backward).
    /// Pass distinct monotonic <paramref name="prevContentToken"/> and
    /// <paramref name="nextContentToken"/> values when reusing pooled GPU textures
    /// whose pixels are overwritten by compute shaders without incrementing
    /// <see cref="GpuTexture.Generation"/>.
    /// </summary>
    public GpuTexture EstimateFlow(
        GpuTexture prevFrame,
        GpuTexture nextFrame,
        OpticalFlowQualitySettings quality,
        ulong prevContentToken = 0,
        ulong nextContentToken = 0)
    {
        ArgumentNullException.ThrowIfNull(prevFrame);
        ArgumentNullException.ThrowIfNull(nextFrame);
        ObjectDisposedException.ThrowIf(_disposed, this);
        quality.Validate();
        ValidateSourcePair(prevFrame, nextFrame);

        var cacheKey = new FlowCacheKey(
            prevFrame.Id,
            prevFrame.Generation,
            prevContentToken,
            nextFrame.Id,
            nextFrame.Generation,
            nextContentToken,
            quality);

        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            int levels = ComputeEffectiveLevels(prevFrame.Width, prevFrame.Height, quality.PyramidLevels);
            EnsurePyramidResources(prevFrame.Width, prevFrame.Height, levels);

            if (_cachedFlowKey == cacheKey && _smoothedFlow is not null && !_smoothedFlow.IsDisposed)
            {
                FlowCacheHitCount++;
                return quality.SmoothingRadius > 0 ? _smoothedFlow : _flowPyramid[0];
            }

            EstimateFlowCore(prevFrame, nextFrame, levels, quality);
            _cachedFlowKey = cacheKey;
            FlowEstimationCount++;
            return quality.SmoothingRadius > 0 ? _smoothedFlow! : _flowPyramid[0];
        }
    }

    /// <summary>
    /// Synthesizes a retimed frame at fractional <paramref name="blendAlpha"/> in [0, 1]
    /// between <paramref name="prevFrame"/> and <paramref name="nextFrame"/> into
    /// <paramref name="output"/>. Optionally returns the computed bidirectional flow texture.
    /// </summary>
    public GpuTexture? SynthesizeFrame(
        GpuTexture prevFrame,
        GpuTexture nextFrame,
        GpuTexture output,
        float blendAlpha,
        OpticalFlowRetimeMode mode,
        OpticalFlowQualitySettings quality,
        ulong prevContentToken = 0,
        ulong nextContentToken = 0)
    {
        ArgumentNullException.ThrowIfNull(prevFrame);
        ArgumentNullException.ThrowIfNull(nextFrame);
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_disposed, this);
        quality.Validate();
        ValidateSourcePair(prevFrame, nextFrame);
        ValidateOutput(output, prevFrame.Width, prevFrame.Height);

        bool needsFlow = mode is
            OpticalFlowRetimeMode.OpticalFlowLinear or
            OpticalFlowRetimeMode.OpticalFlowBidirectional or
            OpticalFlowRetimeMode.VisualizeFlow;

        GpuTexture flowTex = needsFlow
            ? EstimateFlow(prevFrame, nextFrame, quality, prevContentToken, nextContentToken)
            : _dummyFlowTexture;

        var warpUniforms = new WarpUniforms
        {
            BlendAlpha = Math.Clamp(blendAlpha, 0f, 1f),
            OcclusionThreshold = quality.OcclusionThreshold,
            FlowScale = quality.FlowScale,
            VisualizeMaxMag = MathF.Max(quality.MaxDisplacementPixels, 1f),
            Mode = (uint)mode
        };

        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            Span<WarpUniforms> uniformSpan = stackalloc WarpUniforms[1];
            uniformSpan[0] = warpUniforms;
            _warpUniform.Write<WarpUniforms>(uniformSpan);

            DispatchWarp(prevFrame, nextFrame, flowTex, output);
        }

        return needsFlow ? flowTex : null;
    }

    private void EstimateFlowCore(
        GpuTexture prevFrame,
        GpuTexture nextFrame,
        int levels,
        OpticalFlowQualitySettings quality)
    {
        // Write per-level estimate uniforms upfront so all levels encode in one command buffer
        for (int level = 0; level < levels; level++)
        {
            bool hasCoarse = level < levels - 1;
            var u = new EstimateUniforms
            {
                SearchRadius = (uint)quality.SearchRadius,
                PatchRadius = (uint)quality.PatchRadius,
                UseCoarsePrior = hasCoarse ? 1u : 0u,
                GradientWeight = quality.GradientWeight,
                RegularizationWeight = quality.RegularizationWeight,
                MaxDisplacement = MathF.Max(1f, quality.MaxDisplacementPixels / (1 << level))
            };
            Span<EstimateUniforms> span = stackalloc EstimateUniforms[1];
            span[0] = u;
            _estimateUniforms[level].Write<EstimateUniforms>(span);
        }

        if (quality.SmoothingRadius > 0)
        {
            Span<SmoothUniforms> smoothSpan = stackalloc SmoothUniforms[1];
            smoothSpan[0] = new SmoothUniforms
            {
                KernelRadius = (uint)quality.SmoothingRadius,
                SpatialSigma = quality.SpatialSigma,
                RangeSigma = quality.RangeSigma,
                FlowSigma = quality.FlowSigma
            };
            _smoothUniform.Write<SmoothUniforms>(smoothSpan);
        }

        IWebGpuApi wgpu = _context.Api;
        var transientBindGroups = new List<nint>(levels * 3 + 2);
        CommandEncoder* encoder = null;
        CommandBuffer* commandBuffer = null;

        try
        {
            var encDesc = new CommandEncoderDescriptor();
            encoder = wgpu.DeviceCreateCommandEncoder(_context.Device, &encDesc);
            if (encoder == null)
            {
                throw new InvalidOperationException("Failed to create optical-flow command encoder.");
            }

            // 1. Build prev & next feature pyramids (level 0 extraction + levels 1..L-1 downsample)
            EncodeDownsamplePass(encoder, _lumaLevel0Pipeline, prevFrame, _prevPyramid[0], transientBindGroups);
            EncodeDownsamplePass(encoder, _lumaLevel0Pipeline, nextFrame, _nextPyramid[0], transientBindGroups);
            for (int level = 1; level < levels; level++)
            {
                EncodeDownsamplePass(encoder, _downsamplePipeline, _prevPyramid[level - 1], _prevPyramid[level], transientBindGroups);
                EncodeDownsamplePass(encoder, _downsamplePipeline, _nextPyramid[level - 1], _nextPyramid[level], transientBindGroups);
            }

            // 2. Coarse-to-fine bidirectional optical-flow estimation
            for (int level = levels - 1; level >= 0; level--)
            {
                GpuTexture coarse = level == levels - 1
                    ? _dummyFlowTexture
                    : _flowPyramid[level + 1];
                EncodeEstimatePass(
                    encoder,
                    _prevPyramid[level],
                    _nextPyramid[level],
                    coarse,
                    _flowPyramid[level],
                    _estimateUniforms[level],
                    transientBindGroups);
            }

            // 3. Edge-preserving bilateral flow smoothing at full resolution
            if (quality.SmoothingRadius > 0)
            {
                EncodeSmoothPass(
                    encoder,
                    _flowPyramid[0],
                    prevFrame,
                    nextFrame,
                    _smoothedFlow!,
                    transientBindGroups);
            }

            var cbDesc = new CommandBufferDescriptor();
            commandBuffer = wgpu.CommandEncoderFinish(encoder, &cbDesc);
            if (commandBuffer == null)
            {
                throw new InvalidOperationException("Failed to finish optical-flow estimation command buffer.");
            }

            _context.Submit(1, &commandBuffer);
        }
        finally
        {
            if (commandBuffer != null) wgpu.CommandBufferRelease(commandBuffer);
            if (encoder != null) wgpu.CommandEncoderRelease(encoder);
            for (int i = 0; i < transientBindGroups.Count; i++)
            {
                wgpu.BindGroupRelease((BindGroup*)transientBindGroups[i]);
            }
        }
    }

    private void EncodeDownsamplePass(
        CommandEncoder* encoder,
        ComputePipeline* pipeline,
        GpuTexture input,
        GpuTexture output,
        List<nint> transientBindGroups)
    {
        IWebGpuApi wgpu = _context.Api;
        var entries = stackalloc BindGroupEntry[2];
        entries[0] = new BindGroupEntry { Binding = 0, TextureView = input.ViewPtr };
        entries[1] = new BindGroupEntry { Binding = 1, TextureView = output.ViewPtr };
        var bgDesc = new BindGroupDescriptor
        {
            Layout = _downsampleBgl.Handle,
            EntryCount = 2,
            Entries = entries
        };
        BindGroup* bg = wgpu.DeviceCreateBindGroup(_context.Device, &bgDesc);
        if (bg == null)
        {
            throw new InvalidOperationException("Failed to create optical-flow downsample bind group.");
        }
        transientBindGroups.Add((nint)bg);

        var passDesc = new ComputePassDescriptor();
        ComputePassEncoder* pass = wgpu.CommandEncoderBeginComputePass(encoder, &passDesc);
        try
        {
            wgpu.ComputePassEncoderSetPipeline(pass, pipeline);
            wgpu.ComputePassEncoderSetBindGroup(pass, 0, bg, 0, null);
            wgpu.ComputePassEncoderDispatchWorkgroups(
                pass,
                (output.Width + DownsampleWorkgroup - 1) / DownsampleWorkgroup,
                (output.Height + DownsampleWorkgroup - 1) / DownsampleWorkgroup,
                1);
            wgpu.ComputePassEncoderEnd(pass);
        }
        finally
        {
            wgpu.ComputePassEncoderRelease(pass);
        }
    }

    private void EncodeEstimatePass(
        CommandEncoder* encoder,
        GpuTexture prevLevel,
        GpuTexture nextLevel,
        GpuTexture coarseFlow,
        GpuTexture outputFlow,
        GpuBuffer uniform,
        List<nint> transientBindGroups)
    {
        IWebGpuApi wgpu = _context.Api;
        var entries = stackalloc BindGroupEntry[5];
        entries[0] = new BindGroupEntry { Binding = 0, TextureView = prevLevel.ViewPtr };
        entries[1] = new BindGroupEntry { Binding = 1, TextureView = nextLevel.ViewPtr };
        entries[2] = new BindGroupEntry { Binding = 2, TextureView = coarseFlow.ViewPtr };
        entries[3] = new BindGroupEntry { Binding = 3, TextureView = outputFlow.ViewPtr };
        entries[4] = new BindGroupEntry { Binding = 4, Buffer = uniform.BufferPtr, Offset = 0, Size = 32 };
        var bgDesc = new BindGroupDescriptor
        {
            Layout = _estimateBgl.Handle,
            EntryCount = 5,
            Entries = entries
        };
        BindGroup* bg = wgpu.DeviceCreateBindGroup(_context.Device, &bgDesc);
        if (bg == null)
        {
            throw new InvalidOperationException("Failed to create optical-flow estimate bind group.");
        }
        transientBindGroups.Add((nint)bg);

        var passDesc = new ComputePassDescriptor();
        ComputePassEncoder* pass = wgpu.CommandEncoderBeginComputePass(encoder, &passDesc);
        try
        {
            wgpu.ComputePassEncoderSetPipeline(pass, _estimatePipeline);
            wgpu.ComputePassEncoderSetBindGroup(pass, 0, bg, 0, null);
            wgpu.ComputePassEncoderDispatchWorkgroups(
                pass,
                (outputFlow.Width + EstimateWorkgroup - 1) / EstimateWorkgroup,
                (outputFlow.Height + EstimateWorkgroup - 1) / EstimateWorkgroup,
                1);
            wgpu.ComputePassEncoderEnd(pass);
        }
        finally
        {
            wgpu.ComputePassEncoderRelease(pass);
        }
    }

    private void EncodeSmoothPass(
        CommandEncoder* encoder,
        GpuTexture inputFlow,
        GpuTexture prevGuide,
        GpuTexture nextGuide,
        GpuTexture outputFlow,
        List<nint> transientBindGroups)
    {
        IWebGpuApi wgpu = _context.Api;
        var entries = stackalloc BindGroupEntry[5];
        entries[0] = new BindGroupEntry { Binding = 0, TextureView = inputFlow.ViewPtr };
        entries[1] = new BindGroupEntry { Binding = 1, TextureView = prevGuide.ViewPtr };
        entries[2] = new BindGroupEntry { Binding = 2, TextureView = nextGuide.ViewPtr };
        entries[3] = new BindGroupEntry { Binding = 3, TextureView = outputFlow.ViewPtr };
        entries[4] = new BindGroupEntry { Binding = 4, Buffer = _smoothUniform.BufferPtr, Offset = 0, Size = 32 };
        var bgDesc = new BindGroupDescriptor
        {
            Layout = _smoothBgl.Handle,
            EntryCount = 5,
            Entries = entries
        };
        BindGroup* bg = wgpu.DeviceCreateBindGroup(_context.Device, &bgDesc);
        if (bg == null)
        {
            throw new InvalidOperationException("Failed to create optical-flow smooth bind group.");
        }
        transientBindGroups.Add((nint)bg);

        var passDesc = new ComputePassDescriptor();
        ComputePassEncoder* pass = wgpu.CommandEncoderBeginComputePass(encoder, &passDesc);
        try
        {
            wgpu.ComputePassEncoderSetPipeline(pass, _smoothPipeline);
            wgpu.ComputePassEncoderSetBindGroup(pass, 0, bg, 0, null);
            wgpu.ComputePassEncoderDispatchWorkgroups(
                pass,
                (outputFlow.Width + SmoothWorkgroup - 1) / SmoothWorkgroup,
                (outputFlow.Height + SmoothWorkgroup - 1) / SmoothWorkgroup,
                1);
            wgpu.ComputePassEncoderEnd(pass);
        }
        finally
        {
            wgpu.ComputePassEncoderRelease(pass);
        }
    }

    private void DispatchWarp(
        GpuTexture prevFrame,
        GpuTexture nextFrame,
        GpuTexture flowTex,
        GpuTexture output)
    {
        IWebGpuApi wgpu = _context.Api;
        BindGroup* bindGroup = null;
        CommandEncoder* encoder = null;
        ComputePassEncoder* pass = null;
        CommandBuffer* commandBuffer = null;

        try
        {
            var entries = stackalloc BindGroupEntry[5];
            entries[0] = new BindGroupEntry { Binding = 0, TextureView = prevFrame.ViewPtr };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = nextFrame.ViewPtr };
            entries[2] = new BindGroupEntry { Binding = 2, TextureView = flowTex.ViewPtr };
            entries[3] = new BindGroupEntry { Binding = 3, TextureView = output.ViewPtr };
            entries[4] = new BindGroupEntry { Binding = 4, Buffer = _warpUniform.BufferPtr, Offset = 0, Size = 32 };
            var bgDesc = new BindGroupDescriptor
            {
                Layout = _warpBgl.Handle,
                EntryCount = 5,
                Entries = entries
            };
            bindGroup = wgpu.DeviceCreateBindGroup(_context.Device, &bgDesc);
            if (bindGroup == null)
            {
                throw new InvalidOperationException("Failed to create optical-flow warp bind group.");
            }

            var encDesc = new CommandEncoderDescriptor();
            encoder = wgpu.DeviceCreateCommandEncoder(_context.Device, &encDesc);
            var passDesc = new ComputePassDescriptor();
            pass = wgpu.CommandEncoderBeginComputePass(encoder, &passDesc);
            wgpu.ComputePassEncoderSetPipeline(pass, _warpPipeline);
            wgpu.ComputePassEncoderSetBindGroup(pass, 0, bindGroup, 0, null);
            wgpu.ComputePassEncoderDispatchWorkgroups(
                pass,
                (output.Width + WarpWorkgroup - 1) / WarpWorkgroup,
                (output.Height + WarpWorkgroup - 1) / WarpWorkgroup,
                1);
            wgpu.ComputePassEncoderEnd(pass);
            wgpu.ComputePassEncoderRelease(pass);
            pass = null;

            var cbDesc = new CommandBufferDescriptor();
            commandBuffer = wgpu.CommandEncoderFinish(encoder, &cbDesc);
            _context.Submit(1, &commandBuffer);
        }
        finally
        {
            if (pass != null) wgpu.ComputePassEncoderRelease(pass);
            if (commandBuffer != null) wgpu.CommandBufferRelease(commandBuffer);
            if (encoder != null) wgpu.CommandEncoderRelease(encoder);
            if (bindGroup != null) wgpu.BindGroupRelease(bindGroup);
        }
    }

    private void EnsurePyramidResources(uint width, uint height, int levels)
    {
        if (_allocatedWidth == width &&
            _allocatedHeight == height &&
            _allocatedLevels == levels)
        {
            return;
        }

        ReleasePyramidResources();

        _prevPyramid = new GpuTexture[levels];
        _nextPyramid = new GpuTexture[levels];
        _flowPyramid = new GpuTexture[levels];

        uint w = width;
        uint h = height;
        for (int level = 0; level < levels; level++)
        {
            _prevPyramid[level] = new GpuTexture(
                _context,
                w,
                h,
                TextureFormat.Rgba16float,
                TextureUsage.TextureBinding | TextureUsage.StorageBinding,
                $"OpticalFlow PrevPyramid L{level}");
            _nextPyramid[level] = new GpuTexture(
                _context,
                w,
                h,
                TextureFormat.Rgba16float,
                TextureUsage.TextureBinding | TextureUsage.StorageBinding,
                $"OpticalFlow NextPyramid L{level}");
            _flowPyramid[level] = new GpuTexture(
                _context,
                w,
                h,
                TextureFormat.Rgba16float,
                TextureUsage.TextureBinding | TextureUsage.StorageBinding | TextureUsage.CopySrc,
                $"OpticalFlow Field L{level}");
            w = Math.Max(1u, (w + 1u) / 2u);
            h = Math.Max(1u, (h + 1u) / 2u);
        }

        _smoothedFlow = new GpuTexture(
            _context,
            width,
            height,
            TextureFormat.Rgba16float,
            TextureUsage.TextureBinding | TextureUsage.StorageBinding | TextureUsage.CopySrc,
            "OpticalFlow Smoothed Field");

        _allocatedWidth = width;
        _allocatedHeight = height;
        _allocatedLevels = levels;
        _cachedFlowKey = null;
    }

    private void ReleasePyramidResources()
    {
        for (int i = 0; i < _prevPyramid.Length; i++) _prevPyramid[i]?.Dispose();
        for (int i = 0; i < _nextPyramid.Length; i++) _nextPyramid[i]?.Dispose();
        for (int i = 0; i < _flowPyramid.Length; i++) _flowPyramid[i]?.Dispose();
        _smoothedFlow?.Dispose();
        _prevPyramid = [];
        _nextPyramid = [];
        _flowPyramid = [];
        _smoothedFlow = null;
        _allocatedWidth = 0;
        _allocatedHeight = 0;
        _allocatedLevels = 0;
        _cachedFlowKey = null;
    }

    private static int ComputeEffectiveLevels(uint width, uint height, int requested)
    {
        int levels = 1;
        uint minDim = Math.Min(width, height);
        while (levels < requested && levels < MaxPyramidLevels && minDim >= 8)
        {
            minDim /= 2;
            levels++;
        }
        return levels;
    }

    private void ValidateSourcePair(GpuTexture prev, GpuTexture next)
    {
        ObjectDisposedException.ThrowIf(prev.IsDisposed, prev);
        ObjectDisposedException.ThrowIf(next.IsDisposed, next);
        if (!ReferenceEquals(prev.Context, _context) || !ReferenceEquals(next.Context, _context))
        {
            throw new ArgumentException("Optical-flow source frames must belong to the executor's WebGPU context.");
        }
        if (prev.Width != next.Width || prev.Height != next.Height)
        {
            throw new ArgumentException("Optical-flow source frames must have identical dimensions.");
        }
        if (!prev.Usage.HasFlag(TextureUsage.TextureBinding) || !next.Usage.HasFlag(TextureUsage.TextureBinding))
        {
            throw new ArgumentException("Optical-flow source frames require TextureBinding usage.");
        }
    }

    private void ValidateOutput(GpuTexture output, uint expectedWidth, uint expectedHeight)
    {
        ObjectDisposedException.ThrowIf(output.IsDisposed, output);
        if (!ReferenceEquals(output.Context, _context))
        {
            throw new ArgumentException("Optical-flow output must belong to the executor's WebGPU context.");
        }
        if (output.Width != expectedWidth || output.Height != expectedHeight)
        {
            throw new ArgumentException("Optical-flow output dimensions must match the source frames.");
        }
        if (!output.Usage.HasFlag(TextureUsage.StorageBinding) || output.Format != TextureFormat.Rgba8Unorm)
        {
            throw new ArgumentException("Optical-flow output requires Rgba8Unorm with StorageBinding usage.");
        }
    }

    private static WgpuBindGroupLayoutLease CreateDownsampleBgl(WgpuContext context)
    {
        var entries = stackalloc BindGroupLayoutEntry[2];
        entries[0] = FloatTextureEntry(0);
        entries[1] = StorageTextureEntry(1, TextureFormat.Rgba16float);
        var desc = new BindGroupLayoutDescriptor { EntryCount = 2, Entries = entries };
        return context.AcquireSharedBindGroupLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", "OpticalFlowDownsampleBgl"),
            &desc);
    }

    private static WgpuBindGroupLayoutLease CreateEstimateBgl(WgpuContext context)
    {
        var entries = stackalloc BindGroupLayoutEntry[5];
        entries[0] = FloatTextureEntry(0);
        entries[1] = FloatTextureEntry(1);
        entries[2] = FloatTextureEntry(2);
        entries[3] = StorageTextureEntry(3, TextureFormat.Rgba16float);
        entries[4] = UniformEntry(4, 32);
        var desc = new BindGroupLayoutDescriptor { EntryCount = 5, Entries = entries };
        return context.AcquireSharedBindGroupLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", "OpticalFlowEstimateBgl"),
            &desc);
    }

    private static WgpuBindGroupLayoutLease CreateSmoothBgl(WgpuContext context)
    {
        var entries = stackalloc BindGroupLayoutEntry[5];
        entries[0] = FloatTextureEntry(0);
        entries[1] = FloatTextureEntry(1);
        entries[2] = FloatTextureEntry(2);
        entries[3] = StorageTextureEntry(3, TextureFormat.Rgba16float);
        entries[4] = UniformEntry(4, 32);
        var desc = new BindGroupLayoutDescriptor { EntryCount = 5, Entries = entries };
        return context.AcquireSharedBindGroupLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", "OpticalFlowSmoothBgl"),
            &desc);
    }

    private static WgpuBindGroupLayoutLease CreateWarpBgl(WgpuContext context)
    {
        var entries = stackalloc BindGroupLayoutEntry[5];
        entries[0] = FloatTextureEntry(0);
        entries[1] = FloatTextureEntry(1);
        entries[2] = FloatTextureEntry(2);
        entries[3] = StorageTextureEntry(3, TextureFormat.Rgba8Unorm);
        entries[4] = UniformEntry(4, 32);
        var desc = new BindGroupLayoutDescriptor { EntryCount = 5, Entries = entries };
        return context.AcquireSharedBindGroupLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", "OpticalFlowWarpBgl"),
            &desc);
    }

    private static BindGroupLayoutEntry FloatTextureEntry(uint binding) =>
        new()
        {
            Binding = binding,
            Visibility = ShaderStage.Compute,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.Float,
                ViewDimension = TextureViewDimension.Dimension2D,
                Multisampled = false
            }
        };

    private static BindGroupLayoutEntry StorageTextureEntry(uint binding, TextureFormat format) =>
        new()
        {
            Binding = binding,
            Visibility = ShaderStage.Compute,
            StorageTexture = new StorageTextureBindingLayout
            {
                Access = StorageTextureAccess.WriteOnly,
                Format = format,
                ViewDimension = TextureViewDimension.Dimension2D
            }
        };

    private static BindGroupLayoutEntry UniformEntry(uint binding, ulong minSize) =>
        new()
        {
            Binding = binding,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                HasDynamicOffset = false,
                MinBindingSize = minSize
            }
        };

    private static WgpuPipelineLayoutLease CreatePipelineLayout(
        WgpuContext context,
        string key,
        BindGroupLayout* bgl)
    {
        var layouts = stackalloc BindGroupLayout*[1] { bgl };
        var desc = new PipelineLayoutDescriptor { BindGroupLayoutCount = 1, BindGroupLayouts = layouts };
        return context.AcquireSharedPipelineLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", key),
            &desc);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        ReleasePyramidResources();
        _dummyFlowTexture.Dispose();
        for (int i = 0; i < _estimateUniforms.Length; i++) _estimateUniforms[i]?.Dispose();
        _smoothUniform.Dispose();
        _warpUniform.Dispose();
        _pipelineCache.Dispose();
        _downsamplePl.Dispose();
        _downsampleBgl.Dispose();
        _estimatePl.Dispose();
        _estimateBgl.Dispose();
        _smoothPl.Dispose();
        _smoothBgl.Dispose();
        _warpPl.Dispose();
        _warpBgl.Dispose();
    }
}

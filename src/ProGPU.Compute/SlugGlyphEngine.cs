using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Text;
using ProGPU.Vector;
using Silk.NET.WebGPU;

namespace ProGPU.Compute;

/// <summary>
/// GPU-driven band-accelerated quadratic &amp; cubic curve glyph renderer (Slug architecture).
/// Compiles each unique glyph outline into horizontal and vertical spatial bands once in
/// font-local coordinates, then evaluates exact curve coverage on the GPU at arbitrary 3D
/// projective transforms, pinch-zoom scales, and DPI scales with zero glyph-atlas thrashing.
/// </summary>
public sealed unsafe class SlugGlyphEngine : IDisposable
{
    private readonly WgpuContext _context;
    private readonly RenderPipelineCache _pipelineCache;
    private readonly SlugGlyphCache _cache;
    private readonly GpuComputeExecutionPreference _executionPreference;
    private readonly GpuComputeExecutionPath _resolvedExecutionPath;

    private ShaderModule* _shaderModule;
    private BindGroupLayout* _renderBindGroupLayout;
    private PipelineLayout* _renderPipelineLayout;
    private BindGroupLayout* _computeBindGroupLayout;
    private PipelineLayout* _computePipelineLayout;
    private ComputePipeline* _computePipeline;

    private GpuBuffer? _uniformBuffer;
    private GpuBuffer? _headersBuffer;
    private GpuBuffer? _bandsBuffer;
    private GpuBuffer? _bandIndicesBuffer;
    private GpuBuffer? _curvesBuffer;
    private GpuBuffer? _instancesBuffer;
    private GpuBuffer? _computePixelsBuffer;

    private uint _uploadedCacheGeneration;
    private int _uploadedGlyphCount;
    private int _uploadedBandCount;
    private int _uploadedBandIndexCount;
    private int _uploadedCurveCount;

    private readonly List<SlugGlyphInstance> _frameInstances = new();
    private readonly List<nint> _retainedFrameBindGroups = new();
    private ulong _lastFrameUploadedCacheBytes;
    private ulong _totalCacheUploadedBytes;
    private bool _isDisposed;

    public SlugGlyphEngine(
        WgpuContext context,
        GpuComputeExecutionPreference executionPreference = GpuComputeExecutionPreference.Fastest,
        SlugGlyphCache? sharedCache = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _cache = sharedCache ?? new SlugGlyphCache();
        _executionPreference = executionPreference;
        _resolvedExecutionPath = GpuComputeExecutionPolicy.ResolveSlugGlyph(
            executionPreference,
            context.AdapterBackendType,
            context.AdapterName);
        _pipelineCache = new RenderPipelineCache(context);
    }

    public SlugGlyphCache Cache => _cache;
    public GpuComputeExecutionPreference ExecutionPreference => _executionPreference;
    public GpuComputeExecutionPath ResolvedExecutionPath => _resolvedExecutionPath;
    public int CachedGlyphCount => _cache.GlyphCount;
    public int CachedCurveCount => _cache.CurveCount;
    public int CachedBandCount => _cache.BandCount;
    public int FrameInstanceCount => _frameInstances.Count;
    public ulong LastFrameUploadedCacheBytes => _lastFrameUploadedCacheBytes;
    public ulong TotalCacheUploadedBytes => _totalCacheUploadedBytes;

    public void BeginFrame()
    {
        ReleaseRetainedFrameBindGroups();
        _frameInstances.Clear();
        _lastFrameUploadedCacheBytes = 0;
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
    /// Queues one glyph instance with an arbitrary 2D or 3D world transform.
    /// Returns the instance index in the current frame, or -1 if the glyph has no outline ink.
    /// </summary>
    public int AddGlyph(
        TtfFont font,
        ushort glyphId,
        float fontSize,
        in Matrix4x4 worldTransform,
        Vector4 color,
        float italicSkew = 0f,
        float scaleX = 1f,
        float coverageGamma = 0f,
        SlugGlyphSampleMode sampleMode = SlugGlyphSampleMode.Analytic,
        bool opticalStemBoost = false,
        float stemBoost = 0f,
        Vector4? clipRect = null,
        float dilationPixels = 1.0f)
    {
        if (!_cache.TryGetOrAddGlyph(font, glyphId, out uint headerIndex, out Vector2 minB, out Vector2 maxB))
        {
            return -1;
        }

        float emScale = fontSize / MathF.Max(1f, font.UnitsPerEm);
        var localToWorld = new Matrix4x4(
            emScale * scaleX, 0f, 0f, 0f,
            emScale * italicSkew, -emScale, 0f, 0f,
            0f, 0f, 1f, 0f,
            0f, 0f, 0f, 1f) * worldTransform;

        return AddCachedGlyphInstance(
            headerIndex,
            minB,
            maxB,
            in localToWorld,
            color,
            coverageGamma,
            sampleMode,
            opticalStemBoost,
            stemBoost,
            clipRect,
            dilationPixels);
    }

    /// <summary>
    /// Queues a pre-cached outline/glyph header with an explicit model matrix (2D or 3D).
    /// </summary>
    public int AddCachedGlyphInstance(
        uint headerIndex,
        Vector2 boundsMin,
        Vector2 boundsMax,
        in Matrix4x4 transform,
        Vector4 color,
        float coverageGamma = 0f,
        SlugGlyphSampleMode sampleMode = SlugGlyphSampleMode.Analytic,
        bool opticalStemBoost = false,
        float stemBoost = 0f,
        Vector4? clipRect = null,
        float dilationPixels = 1.0f)
    {
        int index = _frameInstances.Count;
        _frameInstances.Add(new SlugGlyphInstance
        {
            Transform = transform,
            InvTransform = Matrix4x4.Identity,
            Color = color,
            BoundsMin = boundsMin,
            BoundsMax = boundsMax,
            GlyphIndex = headerIndex,
            SampleMode = (uint)sampleMode,
            Flags = opticalStemBoost ? 1u : 0u,
            ClipEnabled = clipRect.HasValue ? 1u : 0u,
            ClipRect = clipRect ?? Vector4.Zero,
            Extra = new Vector4(coverageGamma, dilationPixels, stemBoost, 0f)
        });
        return index;
    }

    /// <summary>
    /// Uploads any newly observed glyph curves/bands (zero bytes during pinch-zoom or 3D camera motion)
    /// and updates the per-frame instance and uniform buffers.
    /// </summary>
    public void PrepareFrame(
        in Matrix4x4 viewProjection,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale)
    {
        if (_isDisposed) throw new ObjectDisposedException(nameof(SlugGlyphEngine));
        if (_frameInstances.Count == 0 || viewportWidth == 0u || viewportHeight == 0u)
        {
            return;
        }

        // Populate exact 3x3 inverse planar homography for compute/CPU paths.
        Span<SlugGlyphInstance> instances = CollectionsMarshal.AsSpan(_frameInstances);
        for (int i = 0; i < instances.Length; i++)
        {
            Matrix4x4 mvp = instances[i].Transform * viewProjection;
            instances[i].InvTransform = SlugGlyphCache.ComputePlanarInverseHomography(in mvp);
        }

        if (_resolvedExecutionPath is GpuComputeExecutionPath.IntrinsicSimdCpu or GpuComputeExecutionPath.ScalarCpu)
        {
            return;
        }

        SyncCacheBuffersToGpu();
        EnsureUniformAndInstanceBuffers(in viewProjection, viewportWidth, viewportHeight, dpiScale, instances);
    }

    /// <summary>
    /// Renders a contiguous range of queued Slug glyph instances directly inside an active render pass
    /// with full 3D perspective hardware interpolation and screen-space Jacobian antialiasing.
    /// </summary>
    public void DrawGlyphRange(
        RenderPassEncoder* pass,
        TextureFormat targetFormat,
        uint sampleCount,
        GpuBlendMode blendMode,
        uint firstInstance,
        uint instanceCount)
    {
        if (instanceCount == 0u || _frameInstances.Count == 0 || _uniformBuffer == null || _instancesBuffer == null)
        {
            return;
        }

        EnsureShaderModule();
        EnsureRenderLayouts();
        string pipelineKey = $"SlugGlyph_{targetFormat}_{sampleCount}_{blendMode}";
        RenderPipeline* pipeline = _pipelineCache.GetOrCreateRenderPipeline(
            pipelineKey,
            _shaderModule,
            vertexEntry: "vs_slug_glyph",
            fragmentEntry: "fs_slug_glyph",
            targetFormat: targetFormat,
            topology: PrimitiveTopology.TriangleList,
            vertexBufferLayouts: null,
            enableBlend: true,
            sampleCount: Math.Max(1u, sampleCount),
            cullMode: CullMode.None,
            blendMode: blendMode,
            pipelineLayout: _renderPipelineLayout,
            sourceAlphaMode: GpuTextureAlphaMode.Premultiplied);

        var entries = stackalloc BindGroupEntry[6];
        entries[0] = new BindGroupEntry { Binding = 0, Buffer = _uniformBuffer.BufferPtr, Offset = 0, Size = _uniformBuffer.Size };
        entries[1] = new BindGroupEntry { Binding = 1, Buffer = _headersBuffer!.BufferPtr, Offset = 0, Size = _headersBuffer.Size };
        entries[2] = new BindGroupEntry { Binding = 2, Buffer = _bandsBuffer!.BufferPtr, Offset = 0, Size = _bandsBuffer.Size };
        entries[3] = new BindGroupEntry { Binding = 3, Buffer = _bandIndicesBuffer!.BufferPtr, Offset = 0, Size = _bandIndicesBuffer.Size };
        entries[4] = new BindGroupEntry { Binding = 4, Buffer = _curvesBuffer!.BufferPtr, Offset = 0, Size = _curvesBuffer.Size };
        entries[5] = new BindGroupEntry { Binding = 5, Buffer = _instancesBuffer.BufferPtr, Offset = 0, Size = _instancesBuffer.Size };

        var bgDesc = new BindGroupDescriptor { Layout = _renderBindGroupLayout, EntryCount = 6, Entries = entries };
        BindGroup* bindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &bgDesc);
        if (bindGroup == null)
        {
            throw new InvalidOperationException("Failed to create SlugGlyph render bind group.");
        }

        _context.Api.RenderPassEncoderSetPipeline(pass, pipeline);
        _context.Api.RenderPassEncoderSetBindGroup(pass, 0, bindGroup, 0, null);
        _context.Api.RenderPassEncoderDraw(pass, 6u, instanceCount, 0u, firstInstance);
        _retainedFrameBindGroups.Add((nint)bindGroup);
    }

    /// <summary>
    /// Executes GPU compute or CPU fallback rendering of the queued glyph instances into
    /// a caller-owned premultiplied RGBA8 pixel buffer (used by compute mode and differential tests).
    /// </summary>
    public void RenderToRgbaBuffer(
        in Matrix4x4 viewProjection,
        uint width,
        uint height,
        float dpiScale,
        Span<uint> rgbaPixels,
        uint clearColor = 0u)
    {
        PrepareFrame(in viewProjection, width, height, dpiScale);
        int pixelCount = checked((int)(width * height));

        if (_resolvedExecutionPath == GpuComputeExecutionPath.ScalarCpu)
        {
            SlugGlyphCpuRasterizer.RenderScalar(_cache, CollectionsMarshal.AsSpan(_frameInstances), width, height, rgbaPixels, clearColor);
            return;
        }
        if (_resolvedExecutionPath == GpuComputeExecutionPath.IntrinsicSimdCpu)
        {
            SlugGlyphCpuRasterizer.RenderSimd(_cache, CollectionsMarshal.AsSpan(_frameInstances), width, height, rgbaPixels, clearColor);
            return;
        }
        if (_frameInstances.Count == 0 || width == 0u || height == 0u)
        {
            rgbaPixels.Slice(0, pixelCount).Fill(clearColor);
            return;
        }

        if (_resolvedExecutionPath == GpuComputeExecutionPath.NativeCompute)
        {
            RenderViaComputeShader(width, height, rgbaPixels, clearColor);
            return;
        }

        // RasterShader path: render to an offscreen RGBA8Unorm texture and read back.
        using var target = new GpuTexture(
            _context,
            width,
            height,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "SlugGlyph Offscreen Target",
            alphaMode: GpuTextureAlphaMode.Premultiplied);

        var encoderDesc = new CommandEncoderDescriptor();
        CommandEncoder* encoder = _context.Api.DeviceCreateCommandEncoder(_context.Device, &encoderDesc);
        float cr = (clearColor & 255u) / 255f;
        float cg = ((clearColor >> 8) & 255u) / 255f;
        float cb = ((clearColor >> 16) & 255u) / 255f;
        float ca = ((clearColor >> 24) & 255u) / 255f;

        var attachment = new RenderPassColorAttachment
        {
            View = target.ViewPtr,
            LoadOp = LoadOp.Clear,
            StoreOp = StoreOp.Store,
            ClearValue = new Silk.NET.WebGPU.Color { R = cr, G = cg, B = cb, A = ca }
        };
        var rpDesc = new RenderPassDescriptor
        {
            ColorAttachmentCount = 1,
            ColorAttachments = &attachment
        };
        RenderPassEncoder* pass = _context.Api.CommandEncoderBeginRenderPass(encoder, &rpDesc);
        DrawGlyphRange(pass, TextureFormat.Rgba8Unorm, 1u, GpuBlendMode.SrcOver, 0u, (uint)_frameInstances.Count);
        _context.Api.RenderPassEncoderEnd(pass);
        _context.Api.RenderPassEncoderRelease(pass);

        var cmdDesc = new CommandBufferDescriptor();
        CommandBuffer* cmd = _context.Api.CommandEncoderFinish(encoder, &cmdDesc);
        _context.Api.QueueSubmit(_context.Queue, 1, &cmd);
        _context.Api.CommandBufferRelease(cmd);
        _context.Api.CommandEncoderRelease(encoder);

        byte[] bytes = target.ReadPixels();
        MemoryMarshal.Cast<byte, uint>(bytes.AsSpan(0, pixelCount * 4)).CopyTo(rgbaPixels);
    }

    private void RenderViaComputeShader(uint width, uint height, Span<uint> rgbaPixels, uint clearColor)
    {
        EnsureShaderModule();
        EnsureComputeLayouts();
        if (_computePipeline == null)
        {
            _computePipeline = _pipelineCache.GetOrCreateComputePipeline(
                "SlugGlyphCompute",
                _shaderModule,
                "cs_slug_glyph",
                _computePipelineLayout);
        }

        uint pixelCount = checked(width * height);
        uint byteSize = checked(pixelCount * sizeof(uint));
        if (_computePixelsBuffer == null || _computePixelsBuffer.Size < byteSize)
        {
            _computePixelsBuffer?.Dispose();
            _computePixelsBuffer = new GpuBuffer(
                _context,
                Math.Max(256u, byteSize),
                BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc,
                "SlugGlyph Compute Pixels");
        }

        rgbaPixels.Slice(0, (int)pixelCount).Fill(clearColor);
        _computePixelsBuffer.Write<uint>(rgbaPixels.Slice(0, (int)pixelCount));

        var entries = stackalloc BindGroupEntry[7];
        entries[0] = new BindGroupEntry { Binding = 0, Buffer = _uniformBuffer!.BufferPtr, Offset = 0, Size = _uniformBuffer.Size };
        entries[1] = new BindGroupEntry { Binding = 1, Buffer = _headersBuffer!.BufferPtr, Offset = 0, Size = _headersBuffer.Size };
        entries[2] = new BindGroupEntry { Binding = 2, Buffer = _bandsBuffer!.BufferPtr, Offset = 0, Size = _bandsBuffer.Size };
        entries[3] = new BindGroupEntry { Binding = 3, Buffer = _bandIndicesBuffer!.BufferPtr, Offset = 0, Size = _bandIndicesBuffer.Size };
        entries[4] = new BindGroupEntry { Binding = 4, Buffer = _curvesBuffer!.BufferPtr, Offset = 0, Size = _curvesBuffer.Size };
        entries[5] = new BindGroupEntry { Binding = 5, Buffer = _instancesBuffer!.BufferPtr, Offset = 0, Size = _instancesBuffer.Size };
        entries[6] = new BindGroupEntry { Binding = 6, Buffer = _computePixelsBuffer.BufferPtr, Offset = 0, Size = _computePixelsBuffer.Size };

        var bgDesc = new BindGroupDescriptor { Layout = _computeBindGroupLayout, EntryCount = 7, Entries = entries };
        BindGroup* bindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &bgDesc);
        if (bindGroup == null)
        {
            throw new InvalidOperationException("Failed to create SlugGlyph compute bind group.");
        }

        var encoderDesc = new CommandEncoderDescriptor();
        CommandEncoder* encoder = _context.Api.DeviceCreateCommandEncoder(_context.Device, &encoderDesc);
        var passDesc = new ComputePassDescriptor();
        ComputePassEncoder* pass = _context.Api.CommandEncoderBeginComputePass(encoder, &passDesc);
        _context.Api.ComputePassEncoderSetPipeline(pass, _computePipeline);
        _context.Api.ComputePassEncoderSetBindGroup(pass, 0, bindGroup, 0, null);
        _context.Api.ComputePassEncoderDispatchWorkgroups(pass, (width + 7u) / 8u, (height + 7u) / 8u, 1u);
        _context.Api.ComputePassEncoderEnd(pass);
        _context.Api.ComputePassEncoderRelease(pass);

        var cmdDesc = new CommandBufferDescriptor();
        CommandBuffer* cmd = _context.Api.CommandEncoderFinish(encoder, &cmdDesc);
        _context.Api.QueueSubmit(_context.Queue, 1, &cmd);
        _context.Api.CommandBufferRelease(cmd);
        _context.Api.CommandEncoderRelease(encoder);
        _context.Api.BindGroupRelease(bindGroup);

        _computePixelsBuffer.ReadBytes(MemoryMarshal.AsBytes(rgbaPixels.Slice(0, (int)pixelCount)));
    }

    private void EnsureShaderModule()
    {
        if (_shaderModule == null)
        {
            _shaderModule = _pipelineCache.GetOrCreateShader("SlugGlyphShader", Shaders.SlugGlyphShader, "SlugGlyph");
        }
    }

    private void EnsureRenderLayouts()
    {
        if (_renderPipelineLayout != null && _renderBindGroupLayout != null)
        {
            return;
        }

        var entries = stackalloc BindGroupLayoutEntry[6];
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
            Visibility = ShaderStage.Fragment,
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
        entries[5] = new BindGroupLayoutEntry
        {
            Binding = 5,
            Visibility = ShaderStage.Vertex | ShaderStage.Fragment,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.ReadOnlyStorage }
        };

        var bglDesc = new BindGroupLayoutDescriptor { EntryCount = 6, Entries = entries };
        _renderBindGroupLayout = _context.Api.DeviceCreateBindGroupLayout(_context.Device, &bglDesc);
        if (_renderBindGroupLayout == null)
        {
            throw new InvalidOperationException("Failed to create SlugGlyph render bind-group layout.");
        }

        BindGroupLayout* bgl = _renderBindGroupLayout;
        var plDesc = new PipelineLayoutDescriptor { BindGroupLayoutCount = 1, BindGroupLayouts = &bgl };
        _renderPipelineLayout = _context.Api.DeviceCreatePipelineLayout(_context.Device, &plDesc);
        if (_renderPipelineLayout == null)
        {
            throw new InvalidOperationException("Failed to create SlugGlyph render pipeline layout.");
        }
    }

    private void EnsureComputeLayouts()
    {
        if (_computePipelineLayout != null && _computeBindGroupLayout != null)
        {
            return;
        }

        var entries = stackalloc BindGroupLayoutEntry[7];
        entries[0] = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.Uniform }
        };
        for (uint i = 1u; i <= 5u; i++)
        {
            entries[i] = new BindGroupLayoutEntry
            {
                Binding = i,
                Visibility = ShaderStage.Compute,
                Buffer = new BufferBindingLayout { Type = BufferBindingType.ReadOnlyStorage }
            };
        }
        entries[6] = new BindGroupLayoutEntry
        {
            Binding = 6,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout { Type = BufferBindingType.Storage }
        };

        var bglDesc = new BindGroupLayoutDescriptor { EntryCount = 7, Entries = entries };
        _computeBindGroupLayout = _context.Api.DeviceCreateBindGroupLayout(_context.Device, &bglDesc);
        if (_computeBindGroupLayout == null)
        {
            throw new InvalidOperationException("Failed to create SlugGlyph compute bind-group layout.");
        }

        BindGroupLayout* bgl = _computeBindGroupLayout;
        var plDesc = new PipelineLayoutDescriptor { BindGroupLayoutCount = 1, BindGroupLayouts = &bgl };
        _computePipelineLayout = _context.Api.DeviceCreatePipelineLayout(_context.Device, &plDesc);
        if (_computePipelineLayout == null)
        {
            throw new InvalidOperationException("Failed to create SlugGlyph compute pipeline layout.");
        }
    }

    private void SyncCacheBuffersToGpu()
    {
        bool dirty = _uploadedCacheGeneration != _cache.Generation ||
            _headersBuffer == null ||
            _bandsBuffer == null ||
            _bandIndicesBuffer == null ||
            _curvesBuffer == null;
        if (!dirty)
        {
            return;
        }

        ulong uploaded = 0;
        uploaded += SyncStorageBuffer(ref _headersBuffer, _cache.Headers, ref _uploadedGlyphCount, "SlugGlyph Headers");
        uploaded += SyncStorageBuffer(ref _bandsBuffer, _cache.Bands, ref _uploadedBandCount, "SlugGlyph Bands");
        uploaded += SyncStorageBuffer(ref _bandIndicesBuffer, _cache.BandIndices, ref _uploadedBandIndexCount, "SlugGlyph BandIndices");
        uploaded += SyncStorageBuffer(ref _curvesBuffer, _cache.Curves, ref _uploadedCurveCount, "SlugGlyph Curves");

        _uploadedCacheGeneration = _cache.Generation;
        _lastFrameUploadedCacheBytes += uploaded;
        _totalCacheUploadedBytes += uploaded;
    }

    private ulong SyncStorageBuffer<T>(ref GpuBuffer? buffer, ReadOnlySpan<T> data, ref int uploadedCount, string label)
        where T : unmanaged
    {
        uint stride = (uint)sizeof(T);
        uint requiredBytes = Math.Max(stride, checked((uint)data.Length * stride));
        bool reallocated = false;
        if (buffer == null || buffer.Size < requiredBytes)
        {
            buffer?.Dispose();
            uint capacity = Math.Max(requiredBytes, buffer != null ? buffer.Size * 2u : requiredBytes);
            buffer = new GpuBuffer(_context, capacity, BufferUsage.Storage | BufferUsage.CopyDst, label);
            uploadedCount = 0;
            reallocated = true;
        }

        if (data.IsEmpty)
        {
            if (reallocated)
            {
                buffer.WriteSingle(default(T));
            }
            return 0;
        }

        if (reallocated || data.Length < uploadedCount)
        {
            buffer.Write(data);
            uploadedCount = data.Length;
            return (ulong)data.Length * stride;
        }

        if (data.Length > uploadedCount)
        {
            ReadOnlySpan<T> tail = data.Slice(uploadedCount);
            buffer.Write(tail, checked((uint)uploadedCount * stride));
            uploadedCount = data.Length;
            return (ulong)tail.Length * stride;
        }

        return 0;
    }

    private void EnsureUniformAndInstanceBuffers(
        in Matrix4x4 viewProjection,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale,
        ReadOnlySpan<SlugGlyphInstance> instances)
    {
        _uniformBuffer ??= new GpuBuffer(
            _context,
            (uint)sizeof(SlugUniforms),
            BufferUsage.Uniform | BufferUsage.CopyDst,
            "SlugGlyph Uniforms");

        var uniforms = new SlugUniforms
        {
            ViewProjection = viewProjection,
            ViewportSize = new Vector2(viewportWidth, viewportHeight),
            DpiScale = dpiScale,
            InstanceCount = (uint)instances.Length,
            TargetWidth = viewportWidth,
            TargetHeight = viewportHeight,
            Flags = 0u
        };
        _uniformBuffer.WriteSingle(uniforms);

        uint instanceBytes = checked((uint)instances.Length * (uint)sizeof(SlugGlyphInstance));
        if (_instancesBuffer == null || _instancesBuffer.Size < instanceBytes)
        {
            _instancesBuffer?.Dispose();
            uint capacity = Math.Max(instanceBytes, _instancesBuffer != null ? _instancesBuffer.Size * 2u : 4096u);
            _instancesBuffer = new GpuBuffer(_context, capacity, BufferUsage.Storage | BufferUsage.CopyDst, "SlugGlyph Instances");
        }
        _instancesBuffer.Write(instances);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        ReleaseRetainedFrameBindGroups();
        _uniformBuffer?.Dispose();
        _headersBuffer?.Dispose();
        _bandsBuffer?.Dispose();
        _bandIndicesBuffer?.Dispose();
        _curvesBuffer?.Dispose();
        _instancesBuffer?.Dispose();
        _computePixelsBuffer?.Dispose();
        _pipelineCache.Dispose();

        if (_renderPipelineLayout != null)
        {
            _context.Api.PipelineLayoutRelease(_renderPipelineLayout);
            _renderPipelineLayout = null;
        }
        if (_renderBindGroupLayout != null)
        {
            _context.Api.BindGroupLayoutRelease(_renderBindGroupLayout);
            _renderBindGroupLayout = null;
        }
        if (_computePipelineLayout != null)
        {
            _context.Api.PipelineLayoutRelease(_computePipelineLayout);
            _computePipelineLayout = null;
        }
        if (_computeBindGroupLayout != null)
        {
            _context.Api.BindGroupLayoutRelease(_computeBindGroupLayout);
            _computeBindGroupLayout = null;
        }

        GC.SuppressFinalize(this);
    }

    ~SlugGlyphEngine()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _uniformBuffer?.DisposeFromFinalizer();
        _headersBuffer?.DisposeFromFinalizer();
        _bandsBuffer?.DisposeFromFinalizer();
        _bandIndicesBuffer?.DisposeFromFinalizer();
        _curvesBuffer?.DisposeFromFinalizer();
        _instancesBuffer?.DisposeFromFinalizer();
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
                if (_renderPipelineLayout != null)
                {
                    _context.QueuePipelineLayoutDisposal((nint)_renderPipelineLayout);
                    _renderPipelineLayout = null;
                }
                if (_renderBindGroupLayout != null)
                {
                    _context.QueueBindGroupLayoutDisposal((nint)_renderBindGroupLayout);
                    _renderBindGroupLayout = null;
                }
                if (_computePipelineLayout != null)
                {
                    _context.QueuePipelineLayoutDisposal((nint)_computePipelineLayout);
                    _computePipelineLayout = null;
                }
                if (_computeBindGroupLayout != null)
                {
                    _context.QueueBindGroupLayoutDisposal((nint)_computeBindGroupLayout);
                    _computeBindGroupLayout = null;
                }
                _context.QueuePipelineCacheDisposal(_pipelineCache);
            }
        }
        catch { }
    }
}

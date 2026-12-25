using Silk.NET.Core.Native;
using Silk.NET.WebGPU;
using System.Buffers;
using System.Runtime.InteropServices;

namespace ProGPU.DirectX;

public enum ProGpuDirectXCommandKind
{
    SetRenderTargets,
    SetViewport,
    SetScissorRect,
    SetPrimitiveTopology,
    SetVertexBuffer,
    SetIndexBuffer,
    SetConstantBuffer,
    SetInputLayout,
    SetVertexShader,
    SetPixelShader,
    SetGeometryShader,
    SetComputeShader,
    SetBlendState,
    SetDepthStencilState,
    SetRasterizerState,
    SetGraphicsPipeline,
    SetComputePipeline,
    SetBindingSnapshot,
    SetShaderResource,
    SetSampler,
    SetUnorderedAccessView,
    CopyTexture,
    CopyBuffer,
    ResolveTexture,
    GenerateMips,
    ClearRenderTarget,
    ClearDepthStencil,
    Draw,
    DrawIndexed,
    Dispatch,
    Present,
    DrawIndirect,
    DrawIndexedIndirect,
    DispatchIndirect,
    CopyBufferRegion,
    CopySubresourceRegion,
    ExecuteCommandList
}

public sealed record ProGpuDirectXCommand
{
    public required ProGpuDirectXCommandKind Kind { get; init; }
    public ProGpuDirectXTexture2D? Texture { get; init; }
    public ProGpuDirectXBuffer? Buffer { get; init; }
    public DxColor Color { get; init; }
    public DxViewport Viewport { get; init; }
    public DxRect Rect { get; init; }
    public DxPrimitiveTopology Topology { get; init; }
    public DxDrawCall? Draw { get; init; }
    public DxDrawIndexedCall? DrawIndexed { get; init; }
    public DxDrawIndirectCall? DrawIndirect { get; init; }
    public DxDispatchCall? Dispatch { get; init; }
    public DxDispatchIndirectCall? DispatchIndirect { get; init; }
    public ProGpuDirectXShader? Shader { get; init; }
    public ProGpuDirectXShader? VertexShader { get; init; }
    public ProGpuDirectXShader? PixelShader { get; init; }
    public ProGpuDirectXShader? ComputeShader { get; init; }
    public ProGpuDirectXInputLayout? InputLayout { get; init; }
    public ProGpuDirectXGraphicsPipeline? GraphicsPipeline { get; init; }
    public ProGpuDirectXComputePipeline? ComputePipeline { get; init; }
    public IReadOnlyDictionary<uint, ProGpuDirectXBuffer>? VertexBuffers { get; init; }
    public IReadOnlyDictionary<uint, DxVertexBufferBinding>? VertexBufferBindings { get; init; }
    public DxVertexBufferBinding? VertexBufferBinding { get; init; }
    public ProGpuDirectXBuffer? IndexBuffer { get; init; }
    public uint IndexBufferOffsetBytes { get; init; }
    public ProGpuDirectXBuffer? IndirectBuffer { get; init; }
    public ProGpuDirectXTexture2D? DepthStencilTexture { get; init; }
    public ProGpuDirectXRenderTargetView? RenderTargetView { get; init; }
    public IReadOnlyList<ProGpuDirectXRenderTargetView?>? RenderTargetViews { get; init; }
    public ProGpuDirectXDepthStencilView? DepthStencilView { get; init; }
    public ProGpuDirectXShaderResourceView? ShaderResourceView { get; init; }
    public ProGpuDirectXSamplerState? Sampler { get; init; }
    public ProGpuDirectXUnorderedAccessView? UnorderedAccessView { get; init; }
    public ProGpuDirectXBindingSnapshot? BindingSnapshot { get; init; }
    public ProGpuDirectXBindingValidationResult? BindingValidation { get; init; }
    public DxBlendStateDescriptor? BlendState { get; init; }
    public DxColor? BlendFactor { get; init; }
    public uint? SampleMask { get; init; }
    public DxDepthStencilStateDescriptor? DepthStencilState { get; init; }
    public DxRasterizerStateDescriptor? RasterizerState { get; init; }
    public DxConstantBufferBinding? ConstantBufferBinding { get; init; }
    public DxShaderResourceBinding? ResourceBinding { get; init; }
    public DxDepthStencilClearFlags DepthStencilClearFlags { get; init; }
    public uint BufferSlot { get; init; }
    public DxIndexFormat IndexFormat { get; init; }
    public ProGpuDirectXTexture2D? SourceTexture { get; init; }
    public ProGpuDirectXTexture2D? DestinationTexture { get; init; }
    public ProGpuDirectXBuffer? SourceBuffer { get; init; }
    public ProGpuDirectXBuffer? DestinationBuffer { get; init; }
    public DxCopyResourceCall? Copy { get; init; }
    public DxCopyBufferRegionCall? CopyBufferRegion { get; init; }
    public DxCopySubresourceRegionCall? CopySubresourceRegion { get; init; }
    public DxResolveSubresourceCall? Resolve { get; init; }
    public ProGpuDirectXSwapChain? SwapChain { get; init; }
    public bool DeferredExecution { get; init; }
}

public sealed class ProGpuDirectXCommandList : IDisposable
{
    private readonly List<ProGpuDirectXCommand> _commands;
    private bool _isDisposed;

    internal ProGpuDirectXCommandList(ProGpuDirectXDevice device, List<ProGpuDirectXCommand> commands)
    {
        Device = device;
        _commands = commands;
    }

    public ProGpuDirectXDevice Device { get; }

    public IReadOnlyList<ProGpuDirectXCommand> Commands => _commands;

    public bool IsDisposed => _isDisposed;

    internal void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(ProGpuDirectXCommandList));
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        for (var i = 0; i < _commands.Count; i++)
        {
            _commands[i].BindingSnapshot?.Dispose();
        }

        _commands.Clear();
        _isDisposed = true;
    }
}

public sealed unsafe class ProGpuDirectXDeviceContext : IDisposable
{
    private const int MaxPipelineBindGroupCacheEntries = 512;
    private const int MaxDynamicPipelineCacheEntries = 256;
    private const int MaxWireframeIndexCacheEntries = 256;
    private const int WireframeSourceIndexStackByteLimit = 16 * 1024;
    private const int VertexBufferSlotStackLimit = 16;
    private readonly ProGpuDirectXDevice _device;
    private readonly bool _isDeferred;
    private readonly List<ProGpuDirectXCommand> _commands = new();
    private ProGpuDirectXTexture2D? _renderTarget;
    private ProGpuDirectXTexture2D? _depthStencil;
    private ProGpuDirectXRenderTargetView? _renderTargetView;
    private ProGpuDirectXRenderTargetView?[] _renderTargetViews = [];
    private ProGpuDirectXDepthStencilView? _depthStencilView;
    private DxPrimitiveTopology _topology = DxPrimitiveTopology.TriangleList;
    private ProGpuDirectXInputLayout? _inputLayout;
    private ProGpuDirectXShader? _vertexShader;
    private ProGpuDirectXShader? _pixelShader;
    private ProGpuDirectXShader? _geometryShader;
    private ProGpuDirectXShader? _computeShader;
    private ProGpuDirectXGraphicsPipeline? _graphicsPipeline;
    private ProGpuDirectXComputePipeline? _computePipeline;
    private DxBlendStateDescriptor? _blendState;
    private DxColor _blendFactor = new(1f, 1f, 1f, 1f);
    private bool _hasExplicitBlendFactor;
    private uint _sampleMask = 0xFFFFFFFF;
    private DxDepthStencilStateDescriptor? _depthStencilState;
    private DxRasterizerStateDescriptor? _rasterizerState;
    private readonly Dictionary<uint, ProGpuDirectXBuffer> _vertexBuffers = new();
    private readonly Dictionary<uint, DxVertexBufferBinding> _vertexBufferBindings = new();
    private ProGpuDirectXBuffer? _indexBuffer;
    private DxIndexFormat _indexFormat = DxIndexFormat.UInt32;
    private uint _indexBufferOffsetBytes;
    private readonly Dictionary<DxConstantBufferBinding, ProGpuDirectXBuffer?> _constantBuffers = new();
    private readonly Dictionary<DxShaderResourceBinding, ProGpuDirectXShaderResourceView?> _shaderResourceViews = new();
    private readonly Dictionary<DxShaderResourceBinding, ProGpuDirectXSamplerState?> _samplers = new();
    private readonly Dictionary<uint, ProGpuDirectXUnorderedAccessView?> _unorderedAccessViews = new();
    private readonly Dictionary<DxShaderResourceBinding, ProGpuDirectXUnorderedAccessView?> _stageUnorderedAccessViews = new();
    private readonly Dictionary<WireframeIndexCacheKey, WireframeIndexCacheEntry> _wireframeIndexBuffers = new();
    private readonly Dictionary<PipelineBindGroupCacheKey, CachedPipelineBindGroup> _pipelineBindGroupCache = new();
    private readonly Dictionary<DynamicGraphicsPipelineKey, ProGpuDirectXGraphicsPipeline> _dynamicGraphicsPipelines = new();
    private readonly Dictionary<string, ProGpuDirectXGraphicsPipeline> _statefulGraphicsPipelines = new();
    private readonly Dictionary<string, ProGpuDirectXComputePipeline> _statefulComputePipelines = new();
    private bool _isDisposed;

    private readonly record struct PipelineBindGroupCacheKey(bool IsCompute, IntPtr Pipeline, string BindingKey);

    private readonly record struct DynamicGraphicsPipelineKey(
        ProGpuDirectXGraphicsPipeline BasePipeline,
        DxPrimitiveTopology Topology,
        DxIndexFormat? StripIndexFormat,
        DxBlendStateDescriptor BlendState,
        DxDepthStencilStateDescriptor DepthStencilState,
        DxRasterizerStateDescriptor RasterizerState,
        uint SampleMask);

    private sealed class CachedPipelineBindGroup
    {
        public CachedPipelineBindGroup(BindGroup* bindGroup)
        {
            BindGroup = (IntPtr)bindGroup;
        }

        public IntPtr BindGroup { get; }

        public BindGroup* BindGroupPointer => (BindGroup*)BindGroup;

        public void QueueDisposal(ProGPU.Backend.WgpuContext? context)
        {
            if (context is { IsDisposed: false })
            {
                context.QueueBindGroupDisposal(BindGroup);
            }
        }
    }

    private readonly record struct WireframeIndexCacheKey(
        ProGpuDirectXBuffer? SourceIndexBuffer,
        ulong SourceGeneration,
        bool IsIndexed,
        DxPrimitiveTopology Topology,
        DxIndexFormat SourceIndexFormat,
        uint Count,
        uint StartLocation);

    private sealed class WireframeIndexCacheEntry : IDisposable
    {
        public WireframeIndexCacheEntry(ProGPU.Backend.GpuBuffer buffer, uint indexCount)
        {
            Buffer = buffer;
            IndexCount = indexCount;
        }

        public ProGPU.Backend.GpuBuffer Buffer { get; }

        public uint IndexCount { get; }

        public void Dispose()
        {
            Buffer.Dispose();
        }
    }

    internal ProGpuDirectXDeviceContext(ProGpuDirectXDevice device, bool isDeferred = false)
    {
        _device = device;
        _isDeferred = isDeferred;
    }

    public bool IsDeferredContext => _isDeferred;

    public IReadOnlyList<ProGpuDirectXCommand> Commands => _commands;

    public ProGpuDirectXTexture2D? RenderTarget => _renderTarget;

    public ProGpuDirectXTexture2D? DepthStencil => _depthStencil;

    public ProGpuDirectXRenderTargetView? RenderTargetView => _renderTargetView;

    public IReadOnlyList<ProGpuDirectXRenderTargetView?> RenderTargetViews => _renderTargetViews;

    public ProGpuDirectXDepthStencilView? DepthStencilView => _depthStencilView;

    public DxViewport Viewport { get; private set; }

    public DxRect ScissorRect { get; private set; }

    public DxColor BlendFactor => _blendFactor;

    public uint SampleMask => _sampleMask;

    public ProGpuDirectXInputLayout? InputLayout => _inputLayout;

    public ProGpuDirectXShader? VertexShader => _vertexShader;

    public ProGpuDirectXShader? PixelShader => _pixelShader;

    public ProGpuDirectXShader? GeometryShader => _geometryShader;

    public ProGpuDirectXShader? ComputeShader => _computeShader;

    public ProGpuDirectXGraphicsPipeline? GraphicsPipeline => _graphicsPipeline;

    public ProGpuDirectXComputePipeline? ComputePipeline => _computePipeline;

    public IReadOnlyDictionary<DxShaderResourceBinding, ProGpuDirectXShaderResourceView?> ShaderResourceViews => _shaderResourceViews;

    public IReadOnlyDictionary<DxShaderResourceBinding, ProGpuDirectXSamplerState?> Samplers => _samplers;

    public IReadOnlyDictionary<uint, ProGpuDirectXBuffer> VertexBuffers => _vertexBuffers;

    public IReadOnlyDictionary<uint, DxVertexBufferBinding> VertexBufferBindings => _vertexBufferBindings;

    public ProGpuDirectXBuffer? IndexBuffer => _indexBuffer;

    public uint IndexBufferOffsetBytes => _indexBufferOffsetBytes;

    public IReadOnlyDictionary<DxConstantBufferBinding, ProGpuDirectXBuffer?> ConstantBuffers => _constantBuffers;

    public IReadOnlyDictionary<uint, ProGpuDirectXUnorderedAccessView?> UnorderedAccessViews => _unorderedAccessViews;

    public ulong SubmittedDrawCount { get; private set; }

    public ulong SubmittedWireframeDrawCount { get; private set; }

    public ulong SubmittedDispatchCount { get; private set; }

    public ulong SubmittedCopyCount { get; private set; }

    public ulong SubmittedResolveCount { get; private set; }

    public ulong SubmittedClearCount { get; private set; }

    public ulong SubmittedCoalescedPassCount { get; private set; }

    public ulong DrawBindGroupCacheHitCount { get; private set; }

    public ulong DrawBindGroupCacheMissCount { get; private set; }

    public ulong DispatchBindGroupCacheHitCount { get; private set; }

    public ulong DispatchBindGroupCacheMissCount { get; private set; }

    public int CachedPipelineBindGroupCount => _pipelineBindGroupCache.Count;

    public int CachedDynamicGraphicsPipelineCount => _dynamicGraphicsPipelines.Count;

    public void SetRenderTargets(ProGpuDirectXTexture2D? renderTarget, ProGpuDirectXTexture2D? depthStencil = null)
    {
        ThrowIfDisposed();
        if (renderTarget is not null)
        {
            ValidateRenderTargetTexture(renderTarget);
        }

        if (depthStencil is not null)
        {
            ValidateDepthStencilTexture(depthStencil);
        }

        _renderTarget = renderTarget;
        _depthStencil = depthStencil;
        _renderTargetView = null;
        _renderTargetViews = [];
        _depthStencilView = null;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetRenderTargets,
            Texture = renderTarget,
            DepthStencilTexture = depthStencil
        });
    }

    public void SetRenderTargets(
        ProGpuDirectXRenderTargetView? renderTargetView,
        ProGpuDirectXDepthStencilView? depthStencilView = null)
    {
        ThrowIfDisposed();
        if (renderTargetView is not null)
        {
            ValidateRenderTargetTexture(
                renderTargetView.Texture ?? throw new ArgumentException("Render-target view does not reference a texture.", nameof(renderTargetView)));
        }

        if (depthStencilView is not null)
        {
            ValidateDepthStencilTexture(
                depthStencilView.Texture ?? throw new ArgumentException("Depth-stencil view does not reference a texture.", nameof(depthStencilView)));
        }

        _renderTargetView = renderTargetView;
        _renderTargetViews = renderTargetView is null ? [] : [renderTargetView];
        _depthStencilView = depthStencilView;
        _renderTarget = renderTargetView?.Texture;
        _depthStencil = depthStencilView?.Texture;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetRenderTargets,
            Texture = _renderTarget,
            DepthStencilTexture = _depthStencil,
            RenderTargetView = renderTargetView,
            RenderTargetViews = _renderTargetViews,
            DepthStencilView = depthStencilView
        });
    }

    public void SetRenderTargets(
        ReadOnlySpan<ProGpuDirectXRenderTargetView?> renderTargetViews,
        ProGpuDirectXDepthStencilView? depthStencilView = null)
    {
        ThrowIfDisposed();
        if (renderTargetViews.Length > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(renderTargetViews), "DirectX supports at most 8 simultaneous render targets.");
        }

        var snapshot = new ProGpuDirectXRenderTargetView?[renderTargetViews.Length];
        ProGpuDirectXRenderTargetView? primaryView = null;
        for (var i = 0; i < renderTargetViews.Length; i++)
        {
            var rtv = renderTargetViews[i];
            if (rtv is not null)
            {
                ValidateRenderTargetTexture(
                    rtv.Texture ?? throw new ArgumentException("Render-target view does not reference a texture.", nameof(renderTargetViews)));
                primaryView ??= rtv;
            }

            snapshot[i] = rtv;
        }

        if (depthStencilView is not null)
        {
            ValidateDepthStencilTexture(
                depthStencilView.Texture ?? throw new ArgumentException("Depth-stencil view does not reference a texture.", nameof(depthStencilView)));
        }

        _renderTargetViews = snapshot;
        _renderTargetView = primaryView;
        _renderTarget = primaryView?.Texture;
        _depthStencilView = depthStencilView;
        _depthStencil = depthStencilView?.Texture;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetRenderTargets,
            Texture = _renderTarget,
            DepthStencilTexture = _depthStencil,
            RenderTargetView = primaryView,
            RenderTargetViews = snapshot,
            DepthStencilView = depthStencilView
        });
    }

    public void SetViewport(DxViewport viewport)
    {
        ThrowIfDisposed();
        Viewport = viewport;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetViewport,
            Viewport = viewport
        });
    }

    public void SetScissorRect(DxRect rect)
    {
        ThrowIfDisposed();
        ScissorRect = rect;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetScissorRect,
            Rect = rect
        });
    }

    public void SetPrimitiveTopology(DxPrimitiveTopology topology)
    {
        ThrowIfDisposed();
        _topology = topology;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetPrimitiveTopology,
            Topology = topology
        });
    }

    public void SetVertexBuffer(ProGpuDirectXBuffer buffer)
    {
        SetVertexBuffer(0, buffer);
    }

    public void SetVertexBuffer(ProGpuDirectXBuffer buffer, uint strideInBytes, ulong offsetBytes = 0)
    {
        SetVertexBuffer(0, buffer, strideInBytes, offsetBytes);
    }

    public void SetVertexBuffer(uint slot, ProGpuDirectXBuffer buffer)
    {
        SetVertexBuffer(slot, buffer, 0, 0);
    }

    public void SetVertexBuffer(uint slot, ProGpuDirectXBuffer buffer, uint strideInBytes, ulong offsetBytes = 0)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(buffer);
        if ((buffer.Descriptor.Usage & DxBufferUsage.Vertex) == 0)
        {
            throw new ArgumentException("Buffer was not created with vertex-buffer usage.", nameof(buffer));
        }

        if (offsetBytes >= buffer.Descriptor.SizeInBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(offsetBytes), "Vertex-buffer offset must be inside the buffer.");
        }

        if (_device.IsGpuBacked && (offsetBytes % 4ul) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offsetBytes), "GPU-backed vertex-buffer offsets must be aligned to 4 bytes.");
        }

        var binding = new DxVertexBufferBinding(
            buffer,
            ResolveVertexStride(slot, buffer, strideInBytes),
            offsetBytes);

        _vertexBuffers[slot] = buffer;
        _vertexBufferBindings[slot] = binding;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetVertexBuffer,
            BufferSlot = slot,
            Buffer = buffer,
            VertexBufferBinding = binding
        });
    }

    public void SetIndexBuffer(
        ProGpuDirectXBuffer buffer,
        DxIndexFormat indexFormat = DxIndexFormat.UInt32,
        uint offsetBytes = 0)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(buffer);
        if ((buffer.Descriptor.Usage & DxBufferUsage.Index) == 0)
        {
            throw new ArgumentException("Buffer was not created with index-buffer usage.", nameof(buffer));
        }

        if (offsetBytes >= buffer.Descriptor.SizeInBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(offsetBytes), "Index-buffer offset must be inside the buffer.");
        }

        var alignment = indexFormat == DxIndexFormat.UInt16 ? 2u : 4u;
        if ((offsetBytes % alignment) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offsetBytes), $"Index-buffer offset must be aligned to {alignment} bytes.");
        }

        _indexBuffer = buffer;
        _indexFormat = indexFormat;
        _indexBufferOffsetBytes = offsetBytes;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetIndexBuffer,
            IndexFormat = indexFormat,
            IndexBufferOffsetBytes = offsetBytes,
            Buffer = buffer
        });
    }

    public void SetConstantBuffer(uint slot, ProGpuDirectXBuffer buffer)
    {
        SetConstantBuffer(DxShaderStage.Vertex, slot, buffer);
    }

    public void SetConstantBuffer(DxShaderStage stage, uint slot, ProGpuDirectXBuffer? buffer)
    {
        ThrowIfDisposed();
        if (buffer is not null && (buffer.Descriptor.Usage & DxBufferUsage.Constant) == 0)
        {
            throw new ArgumentException("Buffer was not created with constant-buffer usage.", nameof(buffer));
        }

        var binding = new DxConstantBufferBinding(stage, slot);
        _constantBuffers[binding] = buffer;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetConstantBuffer,
            ConstantBufferBinding = binding,
            Buffer = buffer
        });
    }

    public void SetInputLayout(ProGpuDirectXInputLayout? inputLayout)
    {
        ThrowIfDisposed();
        _inputLayout = inputLayout;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetInputLayout,
            InputLayout = inputLayout
        });
    }

    public void SetVertexShader(ProGpuDirectXShader? shader)
    {
        ThrowIfDisposed();
        ValidateShaderStage(shader, DxShaderStage.Vertex);
        _vertexShader = shader;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetVertexShader,
            Shader = shader
        });
    }

    public void SetPixelShader(ProGpuDirectXShader? shader)
    {
        ThrowIfDisposed();
        ValidateShaderStage(shader, DxShaderStage.Pixel);
        _pixelShader = shader;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetPixelShader,
            Shader = shader
        });
    }

    public void SetGeometryShader(ProGpuDirectXShader? shader)
    {
        ThrowIfDisposed();
        ValidateShaderStage(shader, DxShaderStage.Geometry);
        _geometryShader = shader;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetGeometryShader,
            Shader = shader
        });
    }

    public void SetComputeShader(ProGpuDirectXShader? shader)
    {
        ThrowIfDisposed();
        ValidateShaderStage(shader, DxShaderStage.Compute);
        _computeShader = shader;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetComputeShader,
            Shader = shader
        });
    }

    public void SetBlendState(DxBlendStateDescriptor blendState)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(blendState);
        _blendState = blendState;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetBlendState,
            BlendState = blendState
        });
    }

    public void SetBlendState(DxBlendStateDescriptor blendState, DxColor blendFactor, uint sampleMask = 0xFFFFFFFF)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(blendState);
        _blendState = blendState;
        _blendFactor = blendFactor;
        _hasExplicitBlendFactor = true;
        _sampleMask = sampleMask;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetBlendState,
            BlendState = blendState,
            BlendFactor = blendFactor,
            SampleMask = sampleMask
        });
    }

    public void SetDepthStencilState(DxDepthStencilStateDescriptor depthStencilState)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(depthStencilState);
        _depthStencilState = depthStencilState;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetDepthStencilState,
            DepthStencilState = depthStencilState
        });
    }

    public void SetRasterizerState(DxRasterizerStateDescriptor rasterizerState)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(rasterizerState);
        _rasterizerState = rasterizerState;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetRasterizerState,
            RasterizerState = rasterizerState
        });
    }

    public void SetGraphicsPipeline(ProGpuDirectXGraphicsPipeline pipeline)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(pipeline);
        _graphicsPipeline = pipeline;
        _topology = pipeline.Descriptor.Topology;
        _inputLayout = pipeline.EffectiveInputLayout;
        _vertexShader = pipeline.Descriptor.VertexShader;
        _pixelShader = pipeline.Descriptor.PixelShader;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetGraphicsPipeline,
            GraphicsPipeline = pipeline,
            Topology = _topology
        });
    }

    public void SetComputePipeline(ProGpuDirectXComputePipeline pipeline)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(pipeline);
        _computePipeline = pipeline;
        _computeShader = pipeline.Descriptor.ComputeShader;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetComputePipeline,
            ComputePipeline = pipeline
        });
    }

    public void SetShaderResource(DxShaderStage stage, uint slot, ProGpuDirectXShaderResourceView? view)
    {
        ThrowIfDisposed();
        var binding = new DxShaderResourceBinding(stage, slot);
        _shaderResourceViews[binding] = view;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetShaderResource,
            ResourceBinding = binding,
            ShaderResourceView = view
        });
    }

    public void SetSampler(DxShaderStage stage, uint slot, ProGpuDirectXSamplerState? sampler)
    {
        ThrowIfDisposed();
        var binding = new DxShaderResourceBinding(stage, slot);
        _samplers[binding] = sampler;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetSampler,
            ResourceBinding = binding,
            Sampler = sampler
        });
    }

    public void SetUnorderedAccessView(uint slot, ProGpuDirectXUnorderedAccessView? view)
    {
        SetUnorderedAccessView(DxShaderStage.Compute, slot, view);
    }

    public void SetUnorderedAccessView(DxShaderStage stage, uint slot, ProGpuDirectXUnorderedAccessView? view)
    {
        ThrowIfDisposed();
        if (stage is not (DxShaderStage.Compute or DxShaderStage.Pixel))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "DirectX UAVs are supported for Compute and Pixel stages.");
        }

        if (stage == DxShaderStage.Compute)
        {
            _unorderedAccessViews[slot] = view;
        }

        var binding = new DxShaderResourceBinding(stage, slot);
        _stageUnorderedAccessViews[binding] = view;
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetUnorderedAccessView,
            UnorderedAccessView = view,
            ResourceBinding = binding
        });
    }

    public ProGpuDirectXMappedSubresource Map(
        ProGpuDirectXBuffer buffer,
        DxMapMode mode,
        DxMapFlags flags = DxMapFlags.None,
        uint offsetBytes = 0,
        uint? sizeInBytes = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(buffer);
        return buffer.Map(mode, flags, offsetBytes, sizeInBytes);
    }

    public ProGpuDirectXMappedSubresource Map(
        ProGpuDirectXTexture2D texture,
        DxMapMode mode,
        DxMapFlags flags = DxMapFlags.None,
        uint subresource = 0)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        return texture.Map(mode, flags, subresource);
    }

    public ProGpuDirectXMappedSubresource Map(
        ProGpuDirectXTexture3D texture,
        DxMapMode mode,
        DxMapFlags flags = DxMapFlags.None,
        uint subresource = 0)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        return texture.Map(mode, flags, subresource);
    }

    public Task<ProGpuDirectXMappedSubresource> MapAsync(
        ProGpuDirectXBuffer buffer,
        DxMapMode mode,
        DxMapFlags flags = DxMapFlags.None,
        uint offsetBytes = 0,
        uint? sizeInBytes = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(buffer);
        return buffer.MapAsync(mode, flags, offsetBytes, sizeInBytes, cancellationToken);
    }

    public Task<ProGpuDirectXMappedSubresource> MapAsync(
        ProGpuDirectXTexture2D texture,
        DxMapMode mode,
        DxMapFlags flags = DxMapFlags.None,
        uint subresource = 0,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        return texture.MapAsync(mode, flags, subresource, cancellationToken);
    }

    public Task<ProGpuDirectXMappedSubresource> MapAsync(
        ProGpuDirectXTexture3D texture,
        DxMapMode mode,
        DxMapFlags flags = DxMapFlags.None,
        uint subresource = 0,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        return texture.MapAsync(mode, flags, subresource, cancellationToken);
    }

    public void Unmap(ProGpuDirectXMappedSubresource mapping)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(mapping);
        mapping.Unmap();
    }

    public ProGpuDirectXBindingSnapshot CreateBindingSnapshot(DxShaderStage stage, string? label = null)
    {
        return CreateBindingSnapshot(ToStageFlags(stage), label);
    }

    public ProGpuDirectXBindingSnapshot CreateBindingSnapshot(DxShaderStageFlags stages, string? label = null)
    {
        ThrowIfDisposed();
        return CreateBindingSnapshotCore(stages, label ?? "ProGPU DirectX Binding Snapshot");
    }

    public ProGpuDirectXBindingValidationResult ValidateGraphicsPipelineBindings()
    {
        return ValidateGraphicsPipelineBindings(_graphicsPipeline);
    }

    public ProGpuDirectXBindingValidationResult ValidateGraphicsPipelineBindings(ProGpuDirectXGraphicsPipeline? pipeline)
    {
        ThrowIfDisposed();
        if (pipeline is null)
        {
            return ProGpuDirectXBindingValidationResult.Success;
        }

        return ValidateBindingRequirements(
            pipeline.ReflectedBindingRequirementsSupported,
            pipeline.ReflectedBindingRequirementsFailureReason,
            pipeline.ReflectedBindingRequirements);
    }

    public ProGpuDirectXBindingValidationResult ValidateComputePipelineBindings()
    {
        return ValidateComputePipelineBindings(_computePipeline);
    }

    public ProGpuDirectXBindingValidationResult ValidateComputePipelineBindings(ProGpuDirectXComputePipeline? pipeline)
    {
        ThrowIfDisposed();
        if (pipeline is null)
        {
            return ProGpuDirectXBindingValidationResult.Success;
        }

        return ValidateBindingRequirements(
            pipeline.ReflectedBindingRequirementsSupported,
            pipeline.ReflectedBindingRequirementsFailureReason,
            pipeline.ReflectedBindingRequirements);
    }

    public void ApplyBindings(DxShaderStageFlags stages, string? label = null)
    {
        ThrowIfDisposed();
        var snapshot = CreateBindingSnapshotCore(stages, label ?? "ProGPU DirectX Applied Bindings");
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.SetBindingSnapshot,
            BindingSnapshot = snapshot
        });
    }

    public void CopyResource(ProGpuDirectXTexture2D destination, ProGpuDirectXTexture2D source)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);
        ValidateTextureCopy(destination, source);

        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.CopyTexture,
            DestinationTexture = destination,
            SourceTexture = source,
            Copy = new DxCopyResourceCall("Texture2D")
        });
    }

    public void CopyResource(ProGpuDirectXBuffer destination, ProGpuDirectXBuffer source)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);
        if (destination.Descriptor.SizeInBytes < source.Descriptor.SizeInBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(destination), "Destination buffer is smaller than the source buffer.");
        }

        if ((destination.Descriptor.Usage & DxBufferUsage.CopyDestination) == 0)
        {
            throw new ArgumentException("Destination buffer was not created with copy-destination usage.", nameof(destination));
        }

        if ((source.Descriptor.Usage & DxBufferUsage.CopySource) == 0)
        {
            throw new ArgumentException("Source buffer was not created with copy-source usage.", nameof(source));
        }

        var deferShadowSync = _isDeferred || (_device.IsGpuBacked && HasPendingGpuWrites());
        if (!deferShadowSync)
        {
            destination.CopyCpuShadowFrom(source);
        }

        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.CopyBuffer,
            DestinationBuffer = destination,
            SourceBuffer = source,
            Copy = new DxCopyResourceCall("Buffer"),
            DeferredExecution = deferShadowSync
        });
    }

    public void CopyBufferRegion(
        ProGpuDirectXBuffer destination,
        ulong destinationOffsetBytes,
        ProGpuDirectXBuffer source,
        ulong sourceOffsetBytes,
        ulong sizeInBytes)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);
        if ((destination.Descriptor.Usage & DxBufferUsage.CopyDestination) == 0)
        {
            throw new ArgumentException("Destination buffer was not created with copy-destination usage.", nameof(destination));
        }

        if ((source.Descriptor.Usage & DxBufferUsage.CopySource) == 0)
        {
            throw new ArgumentException("Source buffer was not created with copy-source usage.", nameof(source));
        }

        if (sizeInBytes == 0 ||
            sourceOffsetBytes > source.Descriptor.SizeInBytes ||
            sizeInBytes > source.Descriptor.SizeInBytes - sourceOffsetBytes ||
            destinationOffsetBytes > destination.Descriptor.SizeInBytes ||
            sizeInBytes > destination.Descriptor.SizeInBytes - destinationOffsetBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(sizeInBytes), "Buffer copy region exceeds source or destination bounds.");
        }

        var deferShadowSync = _isDeferred || (_device.IsGpuBacked && HasPendingGpuWrites());
        if (!deferShadowSync)
        {
            destination.CopyCpuShadowRegionFrom(source, destinationOffsetBytes, sourceOffsetBytes, sizeInBytes);
        }

        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.CopyBufferRegion,
            DestinationBuffer = destination,
            SourceBuffer = source,
            CopyBufferRegion = new DxCopyBufferRegionCall(destinationOffsetBytes, sourceOffsetBytes, sizeInBytes),
            DeferredExecution = deferShadowSync
        });
    }

    public void CopySubresourceRegion(
        ProGpuDirectXTexture2D destination,
        uint destinationSubresource,
        uint destinationX,
        uint destinationY,
        uint destinationZ,
        ProGpuDirectXTexture2D source,
        uint sourceSubresource,
        DxBox? sourceBox = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);
        if ((destination.Descriptor.Usage & DxTextureUsage.CopyDestination) == 0)
        {
            throw new ArgumentException("Destination texture was not created with copy-destination usage.", nameof(destination));
        }

        if ((source.Descriptor.Usage & DxTextureUsage.CopySource) == 0)
        {
            throw new ArgumentException("Source texture was not created with copy-source usage.", nameof(source));
        }

        _ = GetTexture2DSubresourceInfo(destination.Descriptor, destinationSubresource);
        _ = GetTexture2DSubresourceInfo(source.Descriptor, sourceSubresource);
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.CopySubresourceRegion,
            DestinationTexture = destination,
            SourceTexture = source,
            CopySubresourceRegion = new DxCopySubresourceRegionCall(
                destinationSubresource,
                destinationX,
                destinationY,
                destinationZ,
                sourceSubresource,
                sourceBox)
        });
    }

    public void UpdateSubresource<T>(ProGpuDirectXBuffer destination, ReadOnlySpan<T> data, uint offsetBytes = 0)
        where T : unmanaged
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(data, offsetBytes);
    }

    public void UpdateSubresource<T>(ProGpuDirectXTexture2D destination, uint subresource, ReadOnlySpan<T> data)
        where T : unmanaged
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(destination);
        destination.WritePixels(data, subresource);
    }

    public void ResolveResource(ProGpuDirectXTexture2D destination, ProGpuDirectXTexture2D source)
    {
        ResolveSubresource(destination, 0, source, 0, source.Descriptor.Format);
    }

    public void ResolveSubresource(
        ProGpuDirectXTexture2D destination,
        uint destinationSubresource,
        ProGpuDirectXTexture2D source,
        uint sourceSubresource,
        DxResourceFormat format)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);
        ValidateTextureResolve(destination, source, destinationSubresource, sourceSubresource, format);

        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.ResolveTexture,
            DestinationTexture = destination,
            SourceTexture = source,
            Resolve = new DxResolveSubresourceCall(destinationSubresource, sourceSubresource, format)
        });
    }

    public void GenerateMips(ProGpuDirectXShaderResourceView shaderResourceView)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(shaderResourceView);
        var texture = shaderResourceView.Texture ??
            throw new NotSupportedException("DirectX mip generation currently supports Texture2D shader-resource views.");

        var deferExecution = _isDeferred || HasPendingTextureWrite(texture);
        if (!deferExecution)
        {
            texture.GenerateMips(shaderResourceView.Descriptor);
        }

        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.GenerateMips,
            Texture = texture,
            ShaderResourceView = shaderResourceView,
            DeferredExecution = deferExecution
        });
    }

    public void ClearRenderTarget(ProGpuDirectXTexture2D renderTarget, DxColor color)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(renderTarget);
        ValidateRenderTargetTexture(renderTarget);
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.ClearRenderTarget,
            Texture = renderTarget,
            Color = color
        });
    }

    public void ClearRenderTarget(ProGpuDirectXRenderTargetView renderTargetView, DxColor color)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(renderTargetView);
        var renderTarget = renderTargetView.Texture ?? throw new ArgumentException("Render-target view does not reference a texture.", nameof(renderTargetView));
        ValidateRenderTargetTexture(renderTarget);
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.ClearRenderTarget,
            Texture = renderTarget,
            RenderTargetView = renderTargetView,
            Color = color
        });
    }

    public void ClearDepthStencil(ProGpuDirectXTexture2D depthStencil, float depth = 1f, byte stencil = 0)
    {
        ClearDepthStencil(depthStencil, DxDepthStencilClearFlags.DepthStencil, depth, stencil);
    }

    public void ClearDepthStencil(
        ProGpuDirectXDepthStencilView depthStencilView,
        float depth = 1f,
        byte stencil = 0)
    {
        ClearDepthStencil(depthStencilView, DxDepthStencilClearFlags.DepthStencil, depth, stencil);
    }

    public void ClearDepthStencil(
        ProGpuDirectXDepthStencilView depthStencilView,
        DxDepthStencilClearFlags clearFlags,
        float depth = 1f,
        byte stencil = 0)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(depthStencilView);
        if (clearFlags == DxDepthStencilClearFlags.None)
        {
            throw new ArgumentOutOfRangeException(nameof(clearFlags), "At least one depth-stencil clear flag is required.");
        }

        var depthStencil = depthStencilView.Texture ?? throw new ArgumentException("Depth-stencil view does not reference a texture.", nameof(depthStencilView));
        ValidateDepthStencilTexture(depthStencil);
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.ClearDepthStencil,
            Texture = depthStencil,
            DepthStencilView = depthStencilView,
            DepthStencilClearFlags = clearFlags,
            Color = new DxColor(depth, stencil / 255f, 0f, 0f)
        });
    }

    public void ClearDepthStencil(
        ProGpuDirectXTexture2D depthStencil,
        DxDepthStencilClearFlags clearFlags,
        float depth = 1f,
        byte stencil = 0)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(depthStencil);
        if (clearFlags == DxDepthStencilClearFlags.None)
        {
            throw new ArgumentOutOfRangeException(nameof(clearFlags), "At least one depth-stencil clear flag is required.");
        }

        ValidateDepthStencilTexture(depthStencil);
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.ClearDepthStencil,
            Texture = depthStencil,
            DepthStencilClearFlags = clearFlags,
            Color = new DxColor(depth, stencil / 255f, 0f, 0f)
        });
    }

    public void Draw(uint vertexCount, uint startVertexLocation = 0, uint instanceCount = 1, uint startInstanceLocation = 0)
    {
        ThrowIfDisposed();
        var draw = new DxDrawCall(_topology, vertexCount, startVertexLocation, instanceCount, startInstanceLocation);
        var bindingValidation = ValidateGraphicsPipelineBindings(_graphicsPipeline);
        ThrowIfBindingValidationFails(bindingValidation);
        ValidateDrawTargets(_graphicsPipeline);
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.Draw,
            Texture = _renderTarget,
            DepthStencilTexture = _depthStencil,
            RenderTargetView = _renderTargetView,
            RenderTargetViews = SnapshotRenderTargetViews(),
            DepthStencilView = _depthStencilView,
            Topology = _topology,
            Viewport = Viewport,
            Rect = ScissorRect,
            Draw = draw,
            GraphicsPipeline = _graphicsPipeline,
            VertexShader = _vertexShader,
            PixelShader = _pixelShader,
            InputLayout = _inputLayout,
            BlendState = _blendState,
            BlendFactor = _hasExplicitBlendFactor ? _blendFactor : null,
            SampleMask = _sampleMask,
            DepthStencilState = _depthStencilState,
            RasterizerState = _rasterizerState,
            VertexBuffers = SnapshotVertexBuffers(),
            VertexBufferBindings = SnapshotVertexBufferBindings(),
            BindingSnapshot = CreateBindingSnapshotCore(
                DxShaderStageFlags.AllGraphics,
                "ProGPU DirectX Draw Bindings",
                createStandaloneBackendBindGroup: false),
            BindingValidation = bindingValidation
        });
    }

    public void DrawInstanced(
        uint vertexCountPerInstance,
        uint instanceCount,
        uint startVertexLocation = 0,
        uint startInstanceLocation = 0)
    {
        Draw(vertexCountPerInstance, startVertexLocation, instanceCount, startInstanceLocation);
    }

    public void DrawIndexed(
        uint indexCount,
        uint startIndexLocation = 0,
        int baseVertexLocation = 0,
        uint instanceCount = 1,
        uint startInstanceLocation = 0,
        DxIndexFormat? indexFormat = null)
    {
        ThrowIfDisposed();
        var effectiveIndexFormat = indexFormat ?? _indexFormat;
        var draw = new DxDrawIndexedCall(
            _topology,
            indexCount,
            startIndexLocation,
            baseVertexLocation,
            instanceCount,
            startInstanceLocation,
            effectiveIndexFormat);
        var bindingValidation = ValidateGraphicsPipelineBindings(_graphicsPipeline);
        ThrowIfBindingValidationFails(bindingValidation);
        ValidateDrawTargets(_graphicsPipeline);
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.DrawIndexed,
            Texture = _renderTarget,
            DepthStencilTexture = _depthStencil,
            RenderTargetView = _renderTargetView,
            RenderTargetViews = SnapshotRenderTargetViews(),
            DepthStencilView = _depthStencilView,
            Topology = _topology,
            Viewport = Viewport,
            Rect = ScissorRect,
            DrawIndexed = draw,
            GraphicsPipeline = _graphicsPipeline,
            VertexShader = _vertexShader,
            PixelShader = _pixelShader,
            InputLayout = _inputLayout,
            BlendState = _blendState,
            BlendFactor = _hasExplicitBlendFactor ? _blendFactor : null,
            SampleMask = _sampleMask,
            DepthStencilState = _depthStencilState,
            RasterizerState = _rasterizerState,
            VertexBuffers = SnapshotVertexBuffers(),
            VertexBufferBindings = SnapshotVertexBufferBindings(),
            IndexBuffer = _indexBuffer,
            IndexBufferOffsetBytes = _indexBufferOffsetBytes,
            IndexFormat = effectiveIndexFormat,
            BindingSnapshot = CreateBindingSnapshotCore(
                DxShaderStageFlags.AllGraphics,
                "ProGPU DirectX DrawIndexed Bindings",
                createStandaloneBackendBindGroup: false),
            BindingValidation = bindingValidation
        });
    }

    public void DrawIndexedInstanced(
        uint indexCountPerInstance,
        uint instanceCount,
        uint startIndexLocation = 0,
        int baseVertexLocation = 0,
        uint startInstanceLocation = 0,
        DxIndexFormat? indexFormat = null)
    {
        DrawIndexed(
            indexCountPerInstance,
            startIndexLocation,
            baseVertexLocation,
            instanceCount,
            startInstanceLocation,
            indexFormat);
    }

    public void DrawInstancedIndirect(
        ProGpuDirectXBuffer argsBuffer,
        ulong alignedByteOffsetForArgs = 0)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(argsBuffer);
        if ((argsBuffer.Descriptor.Usage & DxBufferUsage.IndirectArguments) == 0)
        {
            throw new ArgumentException("Indirect draw arguments buffer must include IndirectArguments usage.", nameof(argsBuffer));
        }

        if ((alignedByteOffsetForArgs % 4ul) != 0 || alignedByteOffsetForArgs + 16ul > argsBuffer.Descriptor.SizeInBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(alignedByteOffsetForArgs), "Indirect draw arguments offset must be 4-byte aligned and fit 16 bytes.");
        }

        var bindingValidation = ValidateGraphicsPipelineBindings(_graphicsPipeline);
        ThrowIfBindingValidationFails(bindingValidation);
        ValidateDrawTargets(_graphicsPipeline);
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.DrawIndirect,
            Texture = _renderTarget,
            DepthStencilTexture = _depthStencil,
            RenderTargetView = _renderTargetView,
            RenderTargetViews = SnapshotRenderTargetViews(),
            DepthStencilView = _depthStencilView,
            Topology = _topology,
            Viewport = Viewport,
            Rect = ScissorRect,
            IndirectBuffer = argsBuffer,
            DrawIndirect = new DxDrawIndirectCall(_topology, IsIndexed: false, alignedByteOffsetForArgs),
            GraphicsPipeline = _graphicsPipeline,
            VertexShader = _vertexShader,
            PixelShader = _pixelShader,
            InputLayout = _inputLayout,
            BlendState = _blendState,
            BlendFactor = _hasExplicitBlendFactor ? _blendFactor : null,
            SampleMask = _sampleMask,
            DepthStencilState = _depthStencilState,
            RasterizerState = _rasterizerState,
            VertexBuffers = SnapshotVertexBuffers(),
            VertexBufferBindings = SnapshotVertexBufferBindings(),
            BindingSnapshot = CreateBindingSnapshotCore(
                DxShaderStageFlags.AllGraphics,
                "ProGPU DirectX DrawIndirect Bindings",
                createStandaloneBackendBindGroup: false),
            BindingValidation = bindingValidation
        });
    }

    public void DrawIndexedInstancedIndirect(
        ProGpuDirectXBuffer argsBuffer,
        ulong alignedByteOffsetForArgs = 0,
        DxIndexFormat? indexFormat = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(argsBuffer);
        if ((argsBuffer.Descriptor.Usage & DxBufferUsage.IndirectArguments) == 0)
        {
            throw new ArgumentException("Indirect draw arguments buffer must include IndirectArguments usage.", nameof(argsBuffer));
        }

        if ((alignedByteOffsetForArgs % 4ul) != 0 || alignedByteOffsetForArgs + 20ul > argsBuffer.Descriptor.SizeInBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(alignedByteOffsetForArgs), "Indexed indirect draw arguments offset must be 4-byte aligned and fit 20 bytes.");
        }

        var effectiveIndexFormat = indexFormat ?? _indexFormat;
        var bindingValidation = ValidateGraphicsPipelineBindings(_graphicsPipeline);
        ThrowIfBindingValidationFails(bindingValidation);
        ValidateDrawTargets(_graphicsPipeline);
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.DrawIndexedIndirect,
            Texture = _renderTarget,
            DepthStencilTexture = _depthStencil,
            RenderTargetView = _renderTargetView,
            RenderTargetViews = SnapshotRenderTargetViews(),
            DepthStencilView = _depthStencilView,
            Topology = _topology,
            Viewport = Viewport,
            Rect = ScissorRect,
            IndirectBuffer = argsBuffer,
            DrawIndirect = new DxDrawIndirectCall(_topology, IsIndexed: true, alignedByteOffsetForArgs, effectiveIndexFormat),
            GraphicsPipeline = _graphicsPipeline,
            VertexShader = _vertexShader,
            PixelShader = _pixelShader,
            InputLayout = _inputLayout,
            BlendState = _blendState,
            BlendFactor = _hasExplicitBlendFactor ? _blendFactor : null,
            SampleMask = _sampleMask,
            DepthStencilState = _depthStencilState,
            RasterizerState = _rasterizerState,
            VertexBuffers = SnapshotVertexBuffers(),
            VertexBufferBindings = SnapshotVertexBufferBindings(),
            IndexBuffer = _indexBuffer,
            IndexBufferOffsetBytes = _indexBufferOffsetBytes,
            IndexFormat = effectiveIndexFormat,
            BindingSnapshot = CreateBindingSnapshotCore(
                DxShaderStageFlags.AllGraphics,
                "ProGPU DirectX DrawIndexedIndirect Bindings",
                createStandaloneBackendBindGroup: false),
            BindingValidation = bindingValidation
        });
    }

    public void Dispatch(uint threadGroupCountX, uint threadGroupCountY, uint threadGroupCountZ)
    {
        ThrowIfDisposed();
        if (threadGroupCountX == 0 || threadGroupCountY == 0 || threadGroupCountZ == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(threadGroupCountX), "Dispatch dimensions must be non-zero.");
        }

        var bindingValidation = ValidateComputePipelineBindings(_computePipeline);
        ThrowIfBindingValidationFails(bindingValidation);
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.Dispatch,
            Dispatch = new DxDispatchCall(threadGroupCountX, threadGroupCountY, threadGroupCountZ),
            ComputePipeline = _computePipeline,
            ComputeShader = _computeShader,
            BindingSnapshot = CreateBindingSnapshotCore(
                DxShaderStageFlags.Compute,
                "ProGPU DirectX Dispatch Bindings",
                createStandaloneBackendBindGroup: false),
            BindingValidation = bindingValidation
        });
    }

    public void DispatchIndirect(
        ProGpuDirectXBuffer argsBuffer,
        ulong alignedByteOffsetForArgs = 0)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(argsBuffer);
        if ((argsBuffer.Descriptor.Usage & DxBufferUsage.IndirectArguments) == 0)
        {
            throw new ArgumentException("Indirect dispatch arguments buffer must include IndirectArguments usage.", nameof(argsBuffer));
        }

        if ((alignedByteOffsetForArgs % 4ul) != 0 || alignedByteOffsetForArgs + 12ul > argsBuffer.Descriptor.SizeInBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(alignedByteOffsetForArgs), "Indirect dispatch arguments offset must be 4-byte aligned and fit 12 bytes.");
        }

        var bindingValidation = ValidateComputePipelineBindings(_computePipeline);
        ThrowIfBindingValidationFails(bindingValidation);
        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.DispatchIndirect,
            IndirectBuffer = argsBuffer,
            DispatchIndirect = new DxDispatchIndirectCall(alignedByteOffsetForArgs),
            ComputePipeline = _computePipeline,
            ComputeShader = _computeShader,
            BindingSnapshot = CreateBindingSnapshotCore(
                DxShaderStageFlags.Compute,
                "ProGPU DirectX DispatchIndirect Bindings",
                createStandaloneBackendBindGroup: false),
            BindingValidation = bindingValidation
        });
    }

    public void Present(ProGpuDirectXSwapChain swapChain, uint syncInterval = 0)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(swapChain);
        var deferExecution = _isDeferred || (_device.IsGpuBacked && HasPendingTextureWrite(swapChain.BackBuffer));
        if (!deferExecution)
        {
            swapChain.Present(syncInterval);
        }

        _commands.Add(new ProGpuDirectXCommand
        {
            Kind = ProGpuDirectXCommandKind.Present,
            Texture = swapChain.BackBuffer,
            SwapChain = swapChain,
            BufferSlot = syncInterval,
            DeferredExecution = deferExecution
        });
    }

    public ProGpuDirectXCommandList FinishCommandList(bool restoreDeferredContextState = false)
    {
        ThrowIfDisposed();
        var recorded = new List<ProGpuDirectXCommand>(_commands);
        _commands.Clear();
        if (!restoreDeferredContextState)
        {
            ResetContextState();
        }

        return new ProGpuDirectXCommandList(_device, recorded);
    }

    public void ExecuteCommandList(ProGpuDirectXCommandList commandList, bool restoreContextState = false)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(commandList);
        commandList.ThrowIfDisposed();
        if (!ReferenceEquals(commandList.Device, _device))
        {
            throw new ArgumentException("Command list was created on a different DirectX device.", nameof(commandList));
        }

        for (var i = 0; i < commandList.Commands.Count; i++)
        {
            _commands.Add(commandList.Commands[i]);
        }

        if (!restoreContextState)
        {
            ResetContextState();
        }
    }

    private void ResetContextState()
    {
        _renderTarget = null;
        _depthStencil = null;
        _renderTargetView = null;
        _renderTargetViews = [];
        _depthStencilView = null;
        _topology = DxPrimitiveTopology.TriangleList;
        _inputLayout = null;
        _vertexShader = null;
        _pixelShader = null;
        _geometryShader = null;
        _computeShader = null;
        _graphicsPipeline = null;
        _computePipeline = null;
        _blendState = null;
        _blendFactor = new DxColor(1f, 1f, 1f, 1f);
        _hasExplicitBlendFactor = false;
        _sampleMask = 0xFFFFFFFF;
        _depthStencilState = null;
        _rasterizerState = null;
        _vertexBuffers.Clear();
        _vertexBufferBindings.Clear();
        _indexBuffer = null;
        _indexBufferOffsetBytes = 0;
        _constantBuffers.Clear();
        _shaderResourceViews.Clear();
        _samplers.Clear();
        _unorderedAccessViews.Clear();
        _stageUnorderedAccessViews.Clear();
    }

    private IReadOnlyList<ProGpuDirectXRenderTargetView?>? SnapshotRenderTargetViews()
    {
        if (_renderTargetViews.Length <= 1)
        {
            return null;
        }

        var copy = new ProGpuDirectXRenderTargetView?[_renderTargetViews.Length];
        Array.Copy(_renderTargetViews, copy, _renderTargetViews.Length);
        return copy;
    }

    private bool HasPendingGpuWrites()
    {
        for (var i = 0; i < _commands.Count; i++)
        {
            var kind = _commands[i].Kind;
            if (kind is ProGpuDirectXCommandKind.ClearRenderTarget or
                ProGpuDirectXCommandKind.ClearDepthStencil or
                ProGpuDirectXCommandKind.Draw or
                ProGpuDirectXCommandKind.DrawIndexed or
                ProGpuDirectXCommandKind.DrawIndirect or
                ProGpuDirectXCommandKind.DrawIndexedIndirect or
                ProGpuDirectXCommandKind.Dispatch or
                ProGpuDirectXCommandKind.DispatchIndirect or
                ProGpuDirectXCommandKind.CopyBuffer or
                ProGpuDirectXCommandKind.CopyBufferRegion or
                ProGpuDirectXCommandKind.CopyTexture or
                ProGpuDirectXCommandKind.CopySubresourceRegion or
                ProGpuDirectXCommandKind.ResolveTexture)
            {
                return true;
            }
        }

        return false;
    }

    private bool HasPendingTextureWrite(ProGpuDirectXTexture2D texture)
    {
        for (var i = 0; i < _commands.Count; i++)
        {
            var cmd = _commands[i];
            if (cmd.Kind is ProGpuDirectXCommandKind.ClearRenderTarget or
                ProGpuDirectXCommandKind.ClearDepthStencil or
                ProGpuDirectXCommandKind.Draw or
                ProGpuDirectXCommandKind.DrawIndexed or
                ProGpuDirectXCommandKind.DrawIndirect or
                ProGpuDirectXCommandKind.DrawIndexedIndirect)
            {
                if (ReferenceEquals(cmd.Texture, texture) ||
                    ReferenceEquals(cmd.DepthStencilTexture, texture) ||
                    ReferenceEquals(cmd.RenderTargetView?.Texture, texture))
                {
                    return true;
                }

                if (cmd.RenderTargetViews is { Count: > 0 } rtvs)
                {
                    for (var j = 0; j < rtvs.Count; j++)
                    {
                        if (ReferenceEquals(rtvs[j]?.Texture, texture))
                        {
                            return true;
                        }
                    }
                }
            }
            else if (cmd.Kind is ProGpuDirectXCommandKind.CopyTexture or
                ProGpuDirectXCommandKind.CopySubresourceRegion or
                ProGpuDirectXCommandKind.ResolveTexture)
            {
                if (ReferenceEquals(cmd.DestinationTexture, texture))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public void ClearRecordedCommands()
    {
        ThrowIfDisposed();
        ClearRecordedCommandResources();
    }

    public void ClearCachedPipelineBindGroups()
    {
        ThrowIfDisposed();
        ClearCachedPipelineBindGroupsCore();
    }

    public void Flush(bool clearRecordedCommands = true)
    {
        ThrowIfDisposed();
        _device.ThrowIfDisposed();
        if (_isDeferred)
        {
            throw new InvalidOperationException("Deferred DirectX contexts cannot call Flush directly; call FinishCommandList and submit on an immediate context.");
        }

        if (_device.Context is { } context && _device.IsGpuBacked)
        {
            ExecuteGpuBackedCommands(context);
            context.CleanupPendingResources();
        }
        else
        {
            ExecuteDeferredMetadataCommands();
        }

        if (clearRecordedCommands)
        {
            ClearRecordedCommandResources();
        }
    }

    private void ExecuteDeferredMetadataCommands()
    {
        for (var i = 0; i < _commands.Count; i++)
        {
            var command = _commands[i];
            if (!command.DeferredExecution)
            {
                continue;
            }

            switch (command.Kind)
            {
                case ProGpuDirectXCommandKind.CopyBuffer:
                    if (command.DestinationBuffer is not null && command.SourceBuffer is not null)
                    {
                        command.DestinationBuffer.CopyCpuShadowFrom(command.SourceBuffer);
                    }
                    break;
                case ProGpuDirectXCommandKind.CopyBufferRegion:
                    if (command.DestinationBuffer is not null &&
                        command.SourceBuffer is not null &&
                        command.CopyBufferRegion is { } copyRegion)
                    {
                        command.DestinationBuffer.CopyCpuShadowRegionFrom(
                            command.SourceBuffer,
                            copyRegion.DestinationOffsetBytes,
                            copyRegion.SourceOffsetBytes,
                            copyRegion.SizeInBytes);
                    }
                    break;
                case ProGpuDirectXCommandKind.GenerateMips:
                    if (command.Texture is not null && command.ShaderResourceView is not null)
                    {
                        command.Texture.GenerateMips(command.ShaderResourceView.Descriptor);
                    }
                    break;
                case ProGpuDirectXCommandKind.Present:
                    command.SwapChain?.Present(command.BufferSlot);
                    break;
            }
        }
    }

    private ProGpuDirectXBindingSnapshot CreateBindingSnapshotCore(
        DxShaderStageFlags stages,
        string label,
        bool createStandaloneBackendBindGroup = true)
    {
        var entries = BuildBindingEntries(stages);
        return new ProGpuDirectXBindingSnapshot(_device, stages, entries, label, createStandaloneBackendBindGroup);
    }

    private ProGpuDirectXBindingValidationResult ValidateBindingRequirements(
        bool requirementsSupported,
        string? failureReason,
        IReadOnlyList<DxReflectedShaderBindingRequirement> requirements)
    {
        if (!requirementsSupported)
        {
            return new ProGpuDirectXBindingValidationResult(
            [
                new ProGpuDirectXBindingValidationIssue(
                    ProGpuDirectXBindingValidationIssueKind.UnsupportedReflectedRequirements,
                    $"DirectX reflected binding requirements are unsupported: {failureReason ?? "unknown failure"}.")
            ]);
        }

        if (requirements.Count == 0)
        {
            return ProGpuDirectXBindingValidationResult.Success;
        }

        var issues = new List<ProGpuDirectXBindingValidationIssue>();
        var requirementCount = requirements.Count;
        for (var requirementIndex = 0; requirementIndex < requirementCount; requirementIndex++)
        {
            var requirement = requirements[requirementIndex];
            var count = requirement.Count == 0 ? 1u : requirement.Count;
            for (uint offset = 0; offset < count; offset++)
            {
                var slot = requirement.Slot + offset;
                if (HasBoundResource(requirement.Stage, requirement.Kind, slot))
                {
                    continue;
                }

                var nativeBinding = ProGpuDirectXNativeBindingMap.GetNativeBinding(
                    requirement.Stage,
                    requirement.Kind,
                    slot,
                    _device.Capabilities.PreferredBindingLayoutMode);
                issues.Add(new ProGpuDirectXBindingValidationIssue(
                    ProGpuDirectXBindingValidationIssueKind.MissingBinding,
                    $"Missing DirectX {requirement.Kind} binding '{requirement.Name}' for {requirement.Stage} slot {slot} (native binding {nativeBinding}).",
                    requirement.Name,
                    requirement.Stage,
                    requirement.Kind,
                    slot,
                    nativeBinding));
            }
        }

        return issues.Count == 0
            ? ProGpuDirectXBindingValidationResult.Success
            : new ProGpuDirectXBindingValidationResult(issues);
    }

    private bool HasBoundResource(DxShaderStage stage, ProGpuDirectXBindingKind kind, uint slot)
    {
        return kind switch
        {
            ProGpuDirectXBindingKind.ConstantBuffer =>
                _constantBuffers.TryGetValue(new DxConstantBufferBinding(stage, slot), out var buffer) &&
                buffer is not null,
            ProGpuDirectXBindingKind.ShaderResourceView =>
                _shaderResourceViews.TryGetValue(new DxShaderResourceBinding(stage, slot), out var view) &&
                view is not null,
            ProGpuDirectXBindingKind.Sampler =>
                _samplers.TryGetValue(new DxShaderResourceBinding(stage, slot), out var sampler) &&
                sampler is not null,
            ProGpuDirectXBindingKind.UnorderedAccessView =>
                stage == DxShaderStage.Compute
                    ? _unorderedAccessViews.TryGetValue(slot, out var unorderedAccessView) && unorderedAccessView is not null
                    : _stageUnorderedAccessViews.TryGetValue(new DxShaderResourceBinding(stage, slot), out var stageUav) && stageUav is not null,
            _ => false
        };
    }

    private void ThrowIfBindingValidationFails(ProGpuDirectXBindingValidationResult validation)
    {
        if (_device.Options.EnableValidation && !validation.IsValid)
        {
            throw new InvalidOperationException(validation.ToExceptionMessage());
        }
    }

    private IReadOnlyDictionary<uint, ProGpuDirectXBuffer> SnapshotVertexBuffers()
    {
        if (_vertexBuffers.Count == 0)
        {
            return new Dictionary<uint, ProGpuDirectXBuffer>();
        }

        var snapshot = new Dictionary<uint, ProGpuDirectXBuffer>(_vertexBuffers.Count);
        var vertexBufferEnumerator = _vertexBuffers.GetEnumerator();
        while (vertexBufferEnumerator.MoveNext())
        {
            var pair = vertexBufferEnumerator.Current;
            snapshot[pair.Key] = pair.Value;
        }

        return snapshot;
    }

    private IReadOnlyDictionary<uint, DxVertexBufferBinding> SnapshotVertexBufferBindings()
    {
        if (_vertexBufferBindings.Count == 0)
        {
            return new Dictionary<uint, DxVertexBufferBinding>();
        }

        var snapshot = new Dictionary<uint, DxVertexBufferBinding>(_vertexBufferBindings.Count);
        var vertexBufferBindingEnumerator = _vertexBufferBindings.GetEnumerator();
        while (vertexBufferBindingEnumerator.MoveNext())
        {
            var pair = vertexBufferBindingEnumerator.Current;
            snapshot[pair.Key] = pair.Value;
        }

        return snapshot;
    }

    private uint ResolveVertexStride(uint slot, ProGpuDirectXBuffer buffer, uint strideInBytes)
    {
        if (strideInBytes > 0)
        {
            return strideInBytes;
        }

        if (buffer.Descriptor.StrideInBytes > 0)
        {
            return buffer.Descriptor.StrideInBytes;
        }

        var inferredStride = _inputLayout?.GetInferredStride(slot) ??
            _graphicsPipeline?.EffectiveInputLayout?.GetInferredStride(slot) ??
            0;
        if (inferredStride > 0)
        {
            return inferredStride;
        }

        throw new ArgumentOutOfRangeException(nameof(strideInBytes), "Vertex-buffer stride must be non-zero or inferable from the active input layout.");
    }

    private IReadOnlyList<ProGpuDirectXBindingEntry> BuildBindingEntries(DxShaderStageFlags stages)
    {
        var entries = new List<ProGpuDirectXBindingEntry>();

        if ((stages & DxShaderStageFlags.Vertex) != 0)
        {
            AddStageBindings(entries, DxShaderStage.Vertex);
        }

        if ((stages & DxShaderStageFlags.Pixel) != 0)
        {
            AddStageBindings(entries, DxShaderStage.Pixel);
        }

        if ((stages & DxShaderStageFlags.Geometry) != 0)
        {
            AddStageBindings(entries, DxShaderStage.Geometry);
        }

        if ((stages & DxShaderStageFlags.Compute) != 0)
        {
            AddStageBindings(entries, DxShaderStage.Compute);
        }

        var layoutMode = _device.Capabilities.PreferredBindingLayoutMode;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            entries[i] = entry with
            {
                NativeBinding = ProGpuDirectXNativeBindingMap.GetNativeBinding(entry.Stage, entry.Kind, entry.Slot, layoutMode)
            };
        }

        entries.Sort(static (left, right) =>
        {
            var comparison = left.NativeBinding.CompareTo(right.NativeBinding);
            return comparison != 0 ? comparison : left.Stage.CompareTo(right.Stage);
        });

        return entries;
    }

    private void AddStageBindings(List<ProGpuDirectXBindingEntry> entries, DxShaderStage stage)
    {
        var constantBufferEnumerator = _constantBuffers.GetEnumerator();
        while (constantBufferEnumerator.MoveNext())
        {
            var pair = constantBufferEnumerator.Current;
            if (pair.Key.Stage == stage && pair.Value is { } buffer)
            {
                entries.Add(new ProGpuDirectXBindingEntry
                {
                    Kind = ProGpuDirectXBindingKind.ConstantBuffer,
                    Stage = stage,
                    Slot = pair.Key.Slot,
                    ConstantBuffer = buffer
                });
            }
        }

        var shaderResourceViewEnumerator = _shaderResourceViews.GetEnumerator();
        while (shaderResourceViewEnumerator.MoveNext())
        {
            var pair = shaderResourceViewEnumerator.Current;
            if (pair.Key.Stage == stage && pair.Value is { } view)
            {
                entries.Add(new ProGpuDirectXBindingEntry
                {
                    Kind = ProGpuDirectXBindingKind.ShaderResourceView,
                    Stage = stage,
                    Slot = pair.Key.Slot,
                    ShaderResourceView = view
                });
            }
        }

        var samplerEnumerator = _samplers.GetEnumerator();
        while (samplerEnumerator.MoveNext())
        {
            var pair = samplerEnumerator.Current;
            if (pair.Key.Stage == stage && pair.Value is { } sampler)
            {
                entries.Add(new ProGpuDirectXBindingEntry
                {
                    Kind = ProGpuDirectXBindingKind.Sampler,
                    Stage = stage,
                    Slot = pair.Key.Slot,
                    Sampler = sampler
                });
            }
        }

        if (stage == DxShaderStage.Compute)
        {
            var unorderedAccessViewEnumerator = _unorderedAccessViews.GetEnumerator();
            while (unorderedAccessViewEnumerator.MoveNext())
            {
                var pair = unorderedAccessViewEnumerator.Current;
                if (pair.Value is { } view)
                {
                    entries.Add(new ProGpuDirectXBindingEntry
                    {
                        Kind = ProGpuDirectXBindingKind.UnorderedAccessView,
                        Stage = stage,
                        Slot = pair.Key,
                        UnorderedAccessView = view
                    });
                }
            }

            return;
        }

        var stageUavEnumerator = _stageUnorderedAccessViews.GetEnumerator();
        while (stageUavEnumerator.MoveNext())
        {
            var pair = stageUavEnumerator.Current;
            if (pair.Key.Stage == stage && pair.Value is { } view)
            {
                entries.Add(new ProGpuDirectXBindingEntry
                {
                    Kind = ProGpuDirectXBindingKind.UnorderedAccessView,
                    Stage = stage,
                    Slot = pair.Key.Slot,
                    UnorderedAccessView = view
                });
            }
        }
    }

    private static DxShaderStageFlags ToStageFlags(DxShaderStage stage)
    {
        return stage switch
        {
            DxShaderStage.Vertex => DxShaderStageFlags.Vertex,
            DxShaderStage.Pixel => DxShaderStageFlags.Pixel,
            DxShaderStage.Geometry => DxShaderStageFlags.Geometry,
            DxShaderStage.Compute => DxShaderStageFlags.Compute,
            _ => DxShaderStageFlags.None
        };
    }

    private void ClearRecordedCommandResources()
    {
        for (var i = 0; i < _commands.Count; i++)
        {
            var command = _commands[i];
            command.BindingSnapshot?.Dispose();
        }

        _commands.Clear();
    }

    private void ExecuteGpuBackedCommands(ProGPU.Backend.WgpuContext context)
    {
        var i = 0;
        while (i < _commands.Count)
        {
            var command = _commands[i];
            if (IsCoalescableRenderPassStart(command.Kind) &&
                TryCollectCoalescedRenderPassBatch(i, out var clears, out var draws, out var nextIndex))
            {
                ExecuteGpuBackedRenderPassBatch(context, clears, draws);
                i = nextIndex;
                continue;
            }

            switch (command.Kind)
            {
                case ProGpuDirectXCommandKind.ClearRenderTarget:
                    ExecuteGpuBackedClearCommand(context, command);
                    break;
                case ProGpuDirectXCommandKind.ClearDepthStencil:
                    ExecuteGpuBackedClearDepthStencilCommand(context, command);
                    break;
                case ProGpuDirectXCommandKind.CopyTexture:
                    ExecuteGpuBackedCopyTextureCommand(command);
                    break;
                case ProGpuDirectXCommandKind.CopyBuffer:
                    ExecuteGpuBackedCopyBufferCommand(context, command);
                    break;
                case ProGpuDirectXCommandKind.CopyBufferRegion:
                    ExecuteGpuBackedCopyBufferRegionCommand(context, command);
                    break;
                case ProGpuDirectXCommandKind.CopySubresourceRegion:
                    ExecuteGpuBackedCopySubresourceRegionCommand(context, command);
                    break;
                case ProGpuDirectXCommandKind.ResolveTexture:
                    ExecuteGpuBackedResolveTextureCommand(context, command);
                    break;
                case ProGpuDirectXCommandKind.GenerateMips:
                    if (command.DeferredExecution &&
                        command.Texture is not null &&
                        command.ShaderResourceView is not null)
                    {
                        command.Texture.GenerateMips(command.ShaderResourceView.Descriptor);
                    }
                    break;
                case ProGpuDirectXCommandKind.Draw:
                case ProGpuDirectXCommandKind.DrawIndexed:
                case ProGpuDirectXCommandKind.DrawIndirect:
                case ProGpuDirectXCommandKind.DrawIndexedIndirect:
                    ExecuteGpuBackedRenderPassBatch(context, clears: null, draws: [command]);
                    break;
                case ProGpuDirectXCommandKind.Dispatch:
                case ProGpuDirectXCommandKind.DispatchIndirect:
                    ExecuteGpuBackedDispatchCommand(context, command);
                    break;
                case ProGpuDirectXCommandKind.Present:
                    if (command.DeferredExecution)
                    {
                        command.SwapChain?.Present(command.BufferSlot);
                    }
                    break;
            }

            i++;
        }
    }

    private static bool IsCoalescableRenderPassStart(ProGpuDirectXCommandKind kind)
    {
        return kind is
            ProGpuDirectXCommandKind.ClearRenderTarget or
            ProGpuDirectXCommandKind.ClearDepthStencil or
            ProGpuDirectXCommandKind.Draw or
            ProGpuDirectXCommandKind.DrawIndexed or
            ProGpuDirectXCommandKind.DrawIndirect or
            ProGpuDirectXCommandKind.DrawIndexedIndirect;
    }

    private static bool IsDrawCommandKind(ProGpuDirectXCommandKind kind)
    {
        return kind is
            ProGpuDirectXCommandKind.Draw or
            ProGpuDirectXCommandKind.DrawIndexed or
            ProGpuDirectXCommandKind.DrawIndirect or
            ProGpuDirectXCommandKind.DrawIndexedIndirect;
    }

    private static bool IsStateOnlyCommandKind(ProGpuDirectXCommandKind kind)
    {
        return kind is
            ProGpuDirectXCommandKind.SetViewport or
            ProGpuDirectXCommandKind.SetScissorRect or
            ProGpuDirectXCommandKind.SetPrimitiveTopology or
            ProGpuDirectXCommandKind.SetVertexBuffer or
            ProGpuDirectXCommandKind.SetIndexBuffer or
            ProGpuDirectXCommandKind.SetConstantBuffer or
            ProGpuDirectXCommandKind.SetInputLayout or
            ProGpuDirectXCommandKind.SetVertexShader or
            ProGpuDirectXCommandKind.SetPixelShader or
            ProGpuDirectXCommandKind.SetGeometryShader or
            ProGpuDirectXCommandKind.SetComputeShader or
            ProGpuDirectXCommandKind.SetBlendState or
            ProGpuDirectXCommandKind.SetDepthStencilState or
            ProGpuDirectXCommandKind.SetRasterizerState or
            ProGpuDirectXCommandKind.SetGraphicsPipeline or
            ProGpuDirectXCommandKind.SetComputePipeline or
            ProGpuDirectXCommandKind.SetBindingSnapshot or
            ProGpuDirectXCommandKind.SetShaderResource or
            ProGpuDirectXCommandKind.SetSampler or
            ProGpuDirectXCommandKind.SetUnorderedAccessView or
            ProGpuDirectXCommandKind.SetRenderTargets;
    }

    private bool TryCollectCoalescedRenderPassBatch(
        int startIndex,
        out List<ProGpuDirectXCommand> clears,
        out List<ProGpuDirectXCommand> draws,
        out int nextIndex)
    {
        clears = [];
        draws = [];
        nextIndex = startIndex;

        var clearedColorViews = new HashSet<IntPtr>();
        var hasClearedDepth = false;
        var cursor = startIndex;

        // Collect 0+ leading clears (skipping pure state-binding commands between clears/draws).
        while (cursor < _commands.Count)
        {
            var cmd = _commands[cursor];
            if (cmd.Kind == ProGpuDirectXCommandKind.ClearRenderTarget)
            {
                var viewPtr = ResolveClearColorView(cmd);
                if (viewPtr == null || !clearedColorViews.Add((IntPtr)viewPtr))
                {
                    return false;
                }

                clears.Add(cmd);
                cursor++;
                continue;
            }

            if (cmd.Kind == ProGpuDirectXCommandKind.ClearDepthStencil)
            {
                var depthPtr = ResolveClearDepthView(cmd);
                if (depthPtr == null || hasClearedDepth)
                {
                    return false;
                }

                hasClearedDepth = true;
                clears.Add(cmd);
                cursor++;
                continue;
            }

            if (IsStateOnlyCommandKind(cmd.Kind))
            {
                cursor++;
                continue;
            }

            break;
        }

        if (cursor >= _commands.Count || !IsDrawCommandKind(_commands[cursor].Kind))
        {
            return false;
        }

        var firstDraw = _commands[cursor];
        if (!TryGetDrawPassSignature(firstDraw, out var baseSignature))
        {
            return false;
        }

        // Every leading clear must match an attachment of the first draw.
        for (var c = 0; c < clears.Count; c++)
        {
            var clr = clears[c];
            if (clr.Kind == ProGpuDirectXCommandKind.ClearRenderTarget)
            {
                var viewPtr = (IntPtr)ResolveClearColorView(clr);
                if (!baseSignature.ContainsColorView(viewPtr))
                {
                    return false;
                }
            }
            else if (clr.Kind == ProGpuDirectXCommandKind.ClearDepthStencil)
            {
                var depthPtr = (IntPtr)ResolveClearDepthView(clr);
                if (!baseSignature.UsesDepthStencil || baseSignature.DepthView != depthPtr)
                {
                    return false;
                }
            }
        }

        draws.Add(firstDraw);
        cursor++;

        // Collect subsequent draws sharing the identical render-pass attachment signature.
        var lastConsumed = cursor;
        while (cursor < _commands.Count)
        {
            var cmd = _commands[cursor];
            if (IsStateOnlyCommandKind(cmd.Kind))
            {
                cursor++;
                continue;
            }

            if (!IsDrawCommandKind(cmd.Kind))
            {
                break;
            }

            if (!TryGetDrawPassSignature(cmd, out var drawSig) ||
                !baseSignature.Equals(drawSig) ||
                DrawSnapshotReferencesAnyPassTarget(cmd.BindingSnapshot, baseSignature))
            {
                break;
            }

            draws.Add(cmd);
            cursor++;
            lastConsumed = cursor;
        }

        if (clears.Count + draws.Count <= 1)
        {
            return false;
        }

        nextIndex = lastConsumed;
        return true;
    }

    private readonly struct RenderPassSignature : IEquatable<RenderPassSignature>
    {
        public readonly IntPtr[] ColorViews;
        public readonly ProGpuDirectXTexture2D?[] ColorTextures;
        public readonly IntPtr DepthView;
        public readonly ProGpuDirectXTexture2D? DepthTexture;
        public readonly bool UsesDepthStencil;
        public readonly bool UsesStencil;

        public RenderPassSignature(
            IntPtr[] colorViews,
            ProGpuDirectXTexture2D?[] colorTextures,
            IntPtr depthView,
            ProGpuDirectXTexture2D? depthTexture,
            bool usesDepthStencil,
            bool usesStencil)
        {
            ColorViews = colorViews;
            ColorTextures = colorTextures;
            DepthView = depthView;
            DepthTexture = depthTexture;
            UsesDepthStencil = usesDepthStencil;
            UsesStencil = usesStencil;
        }

        public bool ContainsColorView(IntPtr view)
        {
            for (var i = 0; i < ColorViews.Length; i++)
            {
                if (ColorViews[i] == view)
                {
                    return true;
                }
            }

            return false;
        }

        public bool Equals(RenderPassSignature other)
        {
            if (UsesDepthStencil != other.UsesDepthStencil ||
                UsesStencil != other.UsesStencil ||
                DepthView != other.DepthView ||
                ColorViews.Length != other.ColorViews.Length)
            {
                return false;
            }

            for (var i = 0; i < ColorViews.Length; i++)
            {
                if (ColorViews[i] != other.ColorViews[i])
                {
                    return false;
                }
            }

            return true;
        }
    }

    private bool TryGetDrawPassSignature(ProGpuDirectXCommand command, out RenderPassSignature signature)
    {
        signature = default;
        if (command.GraphicsPipeline is null && command.VertexShader is null)
        {
            return false;
        }

        var pipeline = TryPeekEffectiveGraphicsPipeline(command);
        if (pipeline is not { HasBackendPipeline: true })
        {
            return false;
        }

        var usesColorTarget = pipeline.Descriptor.PixelShader is not null;
        IntPtr[] colorViews;
        ProGpuDirectXTexture2D?[] colorTextures;
        if (!usesColorTarget)
        {
            colorViews = [];
            colorTextures = [];
        }
        else if (command.RenderTargetViews is { Count: > 0 } mrtViews)
        {
            var count = Math.Min(8, mrtViews.Count);
            colorViews = new IntPtr[count];
            colorTextures = new ProGpuDirectXTexture2D?[count];
            for (var i = 0; i < count; i++)
            {
                var rtv = mrtViews[i];
                var rtTex = rtv?.Texture;
                var gpuTex = rtTex?.GetBackendTexture(rtv!.Descriptor.FirstArraySlice);
                var viewPtr = rtv is { HasBackendTextureView: true } ? rtv.BackendTextureView : gpuTex?.ViewPtr;
                if (gpuTex is not { IsDisposed: false } || viewPtr is null)
                {
                    return false;
                }

                colorViews[i] = (IntPtr)viewPtr;
                colorTextures[i] = rtTex;
            }
        }
        else
        {
            var renderView = command.RenderTargetView;
            var rtTex = renderView?.Texture ?? command.Texture;
            var renderTarget = renderView?.Texture?.GetBackendTexture(renderView.Descriptor.FirstArraySlice) ??
                command.Texture?.BackendTexture;
            var renderTargetView = renderView is { HasBackendTextureView: true }
                ? renderView.BackendTextureView
                : renderTarget?.ViewPtr;
            if (renderTarget is not { IsDisposed: false } || renderTargetView is null)
            {
                return false;
            }

            colorViews = [(IntPtr)renderTargetView];
            colorTextures = [rtTex];
        }

        var depthViewObj = command.DepthStencilView;
        var depthTexObj = depthViewObj?.Texture ?? command.DepthStencilTexture;
        var depthBackend = depthViewObj?.Texture?.GetBackendTexture(depthViewObj.Descriptor.FirstArraySlice) ??
            command.DepthStencilTexture?.BackendTexture;
        var depthViewPtr = depthViewObj is { HasBackendTextureView: true }
            ? depthViewObj.BackendTextureView
            : depthBackend?.ViewPtr;
        var hasDepth = depthBackend is { IsDisposed: false } && depthViewPtr is not null;
        var usesDepth = pipeline.Descriptor.DepthStencilFormat != DxResourceFormat.Unknown &&
            (pipeline.Descriptor.DepthStencilState.DepthEnable || pipeline.Descriptor.DepthStencilState.StencilEnable);
        if (usesDepth && !hasDepth)
        {
            return false;
        }

        var usesStencil = usesDepth &&
            pipeline.Descriptor.DepthStencilState.StencilEnable &&
            ProGpuDirectXFormatConverter.HasStencilAspect(pipeline.Descriptor.DepthStencilFormat);

        signature = new RenderPassSignature(
            colorViews,
            colorTextures,
            usesDepth ? (IntPtr)depthViewPtr : IntPtr.Zero,
            usesDepth ? depthTexObj : null,
            usesDepth,
            usesStencil);
        return true;
    }

    private static bool DrawSnapshotReferencesAnyPassTarget(
        ProGpuDirectXBindingSnapshot? snapshot,
        RenderPassSignature signature)
    {
        if (snapshot is null || snapshot.Entries.Count == 0)
        {
            return false;
        }

        for (var i = 0; i < snapshot.Entries.Count; i++)
        {
            var entry = snapshot.Entries[i];
            var boundTex = entry.ShaderResourceView?.Texture ?? entry.UnorderedAccessView?.Texture;
            if (boundTex is null)
            {
                continue;
            }

            if (ReferenceEquals(boundTex, signature.DepthTexture))
            {
                return true;
            }

            for (var c = 0; c < signature.ColorTextures.Length; c++)
            {
                if (ReferenceEquals(boundTex, signature.ColorTextures[c]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static TextureView* ResolveClearColorView(ProGpuDirectXCommand command)
    {
        var texture = command.RenderTargetView is { } renderTargetResourceView
            ? renderTargetResourceView.Texture?.GetBackendTexture(renderTargetResourceView.Descriptor.FirstArraySlice)
            : command.Texture?.BackendTexture;
        if (texture is not { IsDisposed: false })
        {
            return null;
        }

        return command.RenderTargetView is { HasBackendTextureView: true } renderView
            ? renderView.BackendTextureView
            : texture.ViewPtr;
    }

    private static TextureView* ResolveClearDepthView(ProGpuDirectXCommand command)
    {
        var texture = command.DepthStencilView is { } depthStencilResourceView
            ? depthStencilResourceView.Texture?.GetBackendTexture(depthStencilResourceView.Descriptor.FirstArraySlice)
            : command.Texture?.BackendTexture;
        if (texture is not { IsDisposed: false })
        {
            return null;
        }

        return command.DepthStencilView is { HasBackendTextureView: true } depthView
            ? depthView.BackendTextureView
            : texture.ViewPtr;
    }

    private void ExecuteGpuBackedClearCommand(ProGPU.Backend.WgpuContext context, ProGpuDirectXCommand command)
    {
        var texture = command.RenderTargetView is { } renderTargetResourceView
            ? renderTargetResourceView.Texture?.GetBackendTexture(renderTargetResourceView.Descriptor.FirstArraySlice)
            : command.Texture?.BackendTexture;
        if (texture is not { IsDisposed: false })
        {
            return;
        }

        var renderTargetView = command.RenderTargetView is { HasBackendTextureView: true } renderView
            ? renderView.BackendTextureView
            : texture.ViewPtr;
        if (renderTargetView is null)
        {
            return;
        }

        var labelPtr = SilkMarshal.StringToPtr("ProGPU DirectX Clear Encoder");
        CommandEncoder* encoder = null;
        RenderPassEncoder* pass = null;
        CommandBuffer* commandBuffer = null;
        try
        {
            var encoderDesc = new CommandEncoderDescriptor { Label = (byte*)labelPtr };
            encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &encoderDesc);
            if (encoder == null)
            {
                return;
            }

            var clearColor = command.Color;
            var colorAttachment = new RenderPassColorAttachment
            {
                View = renderTargetView,
                ResolveTarget = null,
                LoadOp = LoadOp.Clear,
                StoreOp = StoreOp.Store,
                ClearValue = new Silk.NET.WebGPU.Color
                {
                    R = clearColor.R,
                    G = clearColor.G,
                    B = clearColor.B,
                    A = clearColor.A
                }
            };

            var passDesc = new RenderPassDescriptor
            {
                ColorAttachmentCount = 1,
                ColorAttachments = &colorAttachment
            };

            pass = context.Api.CommandEncoderBeginRenderPass(encoder, &passDesc);
            if (pass != null)
            {
                context.Api.RenderPassEncoderEnd(pass);
                context.Api.RenderPassEncoderRelease(pass);
                pass = null;
            }

            var commandBufferDesc = new CommandBufferDescriptor();
            commandBuffer = context.Api.CommandEncoderFinish(encoder, &commandBufferDesc);
            if (commandBuffer != null)
            {
                context.Submit(1, &commandBuffer);
                command.Texture?.MarkBackendContentsChanged();
                SubmittedClearCount++;
            }
        }
        finally
        {
            if (commandBuffer != null)
            {
                context.Api.CommandBufferRelease(commandBuffer);
            }

            if (pass != null)
            {
                context.Api.RenderPassEncoderRelease(pass);
            }

            if (encoder != null)
            {
                context.Api.CommandEncoderRelease(encoder);
            }

            SilkMarshal.Free(labelPtr);
        }
    }

    private void ExecuteGpuBackedCopyBufferCommand(ProGPU.Backend.WgpuContext context, ProGpuDirectXCommand command)
    {
        if (command.SourceBuffer?.BackendBuffer is not { BufferPtr: not null } source ||
            command.DestinationBuffer?.BackendBuffer is not { BufferPtr: not null } destination)
        {
            return;
        }

        var labelPtr = SilkMarshal.StringToPtr("ProGPU DirectX CopyBuffer Encoder");
        CommandEncoder* encoder = null;
        CommandBuffer* commandBuffer = null;
        try
        {
            var encoderDesc = new CommandEncoderDescriptor { Label = (byte*)labelPtr };
            encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &encoderDesc);
            if (encoder == null)
            {
                return;
            }

            var copySize = Math.Min(source.AllocatedSize, destination.AllocatedSize);
            if (copySize == 0)
            {
                return;
            }

            context.Api.CommandEncoderCopyBufferToBuffer(
                encoder,
                source.BufferPtr,
                0,
                destination.BufferPtr,
                0,
                copySize);

            var commandBufferDesc = new CommandBufferDescriptor();
            commandBuffer = context.Api.CommandEncoderFinish(encoder, &commandBufferDesc);
            if (commandBuffer != null)
            {
                context.Submit(1, &commandBuffer);
                SubmittedCopyCount++;
            }
        }
        finally
        {
            if (commandBuffer != null)
            {
                context.Api.CommandBufferRelease(commandBuffer);
            }

            if (encoder != null)
            {
                context.Api.CommandEncoderRelease(encoder);
            }

            SilkMarshal.Free(labelPtr);
        }
    }

    private void ExecuteGpuBackedCopyBufferRegionCommand(ProGPU.Backend.WgpuContext context, ProGpuDirectXCommand command)
    {
        if (command.SourceBuffer?.BackendBuffer is not { BufferPtr: not null } source ||
            command.DestinationBuffer?.BackendBuffer is not { BufferPtr: not null } destination ||
            command.CopyBufferRegion is not { } region)
        {
            return;
        }

        var alignedSize = (region.SizeInBytes + 3ul) & ~3ul;
        var maxSource = source.AllocatedSize - region.SourceOffsetBytes;
        var maxDestination = destination.AllocatedSize - region.DestinationOffsetBytes;
        var copySize = Math.Min(alignedSize, Math.Min(maxSource, maxDestination));
        copySize &= ~3ul;
        if (copySize == 0)
        {
            return;
        }

        var labelPtr = SilkMarshal.StringToPtr("ProGPU DirectX CopyBufferRegion Encoder");
        CommandEncoder* encoder = null;
        CommandBuffer* commandBuffer = null;
        try
        {
            var encoderDesc = new CommandEncoderDescriptor { Label = (byte*)labelPtr };
            encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &encoderDesc);
            if (encoder == null)
            {
                return;
            }

            context.Api.CommandEncoderCopyBufferToBuffer(
                encoder,
                source.BufferPtr,
                region.SourceOffsetBytes,
                destination.BufferPtr,
                region.DestinationOffsetBytes,
                copySize);

            var commandBufferDesc = new CommandBufferDescriptor();
            commandBuffer = context.Api.CommandEncoderFinish(encoder, &commandBufferDesc);
            if (commandBuffer != null)
            {
                context.Submit(1, &commandBuffer);
                SubmittedCopyCount++;
            }
        }
        finally
        {
            if (commandBuffer != null)
            {
                context.Api.CommandBufferRelease(commandBuffer);
            }

            if (encoder != null)
            {
                context.Api.CommandEncoderRelease(encoder);
            }

            SilkMarshal.Free(labelPtr);
        }
    }

    private void ExecuteGpuBackedCopySubresourceRegionCommand(ProGPU.Backend.WgpuContext context, ProGpuDirectXCommand command)
    {
        if (command.SourceTexture is not { } sourceResource ||
            command.DestinationTexture is not { } destinationResource ||
            command.CopySubresourceRegion is not { } region)
        {
            return;
        }

        var srcInfo = GetTexture2DSubresourceInfo(sourceResource.Descriptor, region.SourceSubresource);
        var dstInfo = GetTexture2DSubresourceInfo(destinationResource.Descriptor, region.DestinationSubresource);
        var source = sourceResource.GetBackendTextureForSubresource(region.SourceSubresource);
        var destination = destinationResource.GetBackendTextureForSubresource(region.DestinationSubresource);
        if (source is not { IsDisposed: false, TexturePtr: not null } ||
            destination is not { IsDisposed: false, TexturePtr: not null })
        {
            return;
        }

        var srcX = region.SourceBox?.Left ?? 0u;
        var srcY = region.SourceBox?.Top ?? 0u;
        var copyWidth = region.SourceBox is { } box ? box.Width : srcInfo.Width;
        var copyHeight = region.SourceBox is { } box2 ? box2.Height : srcInfo.Height;
        if (copyWidth == 0 || copyHeight == 0)
        {
            return;
        }

        if (srcX + copyWidth > srcInfo.Width ||
            srcY + copyHeight > srcInfo.Height ||
            region.DestinationX + copyWidth > dstInfo.Width ||
            region.DestinationY + copyHeight > dstInfo.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(command), "CopySubresourceRegion exceeds source or destination subresource bounds.");
        }

        var labelPtr = SilkMarshal.StringToPtr("ProGPU DirectX CopySubresourceRegion Encoder");
        CommandEncoder* encoder = null;
        CommandBuffer* commandBuffer = null;
        try
        {
            var encoderDesc = new CommandEncoderDescriptor { Label = (byte*)labelPtr };
            encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &encoderDesc);
            if (encoder == null)
            {
                return;
            }

            var srcCopy = new ImageCopyTexture
            {
                Texture = source.TexturePtr,
                MipLevel = srcInfo.MipLevel,
                Origin = new Origin3D
                {
                    X = srcX,
                    Y = srcY,
                    Z = sourceResource.GetNativeArrayLayerForSubresource(region.SourceSubresource)
                },
                Aspect = TextureAspect.All
            };

            var dstCopy = new ImageCopyTexture
            {
                Texture = destination.TexturePtr,
                MipLevel = dstInfo.MipLevel,
                Origin = new Origin3D
                {
                    X = region.DestinationX,
                    Y = region.DestinationY,
                    Z = destinationResource.GetNativeArrayLayerForSubresource(region.DestinationSubresource)
                },
                Aspect = TextureAspect.All
            };

            var copySize = new Extent3D
            {
                Width = copyWidth,
                Height = copyHeight,
                DepthOrArrayLayers = 1
            };

            context.Api.CommandEncoderCopyTextureToTexture(encoder, &srcCopy, &dstCopy, &copySize);

            var commandBufferDesc = new CommandBufferDescriptor();
            commandBuffer = context.Api.CommandEncoderFinish(encoder, &commandBufferDesc);
            if (commandBuffer != null)
            {
                context.Submit(1, &commandBuffer);
                destinationResource.MarkBackendContentsChanged();
                SubmittedCopyCount++;
            }
        }
        finally
        {
            if (commandBuffer != null)
            {
                context.Api.CommandBufferRelease(commandBuffer);
            }

            if (encoder != null)
            {
                context.Api.CommandEncoderRelease(encoder);
            }

            SilkMarshal.Free(labelPtr);
        }
    }

    private void ExecuteGpuBackedCopyTextureCommand(ProGpuDirectXCommand command)
    {
        var sourceResource = command.SourceTexture;
        var destinationResource = command.DestinationTexture;
        if (sourceResource?.BackendTexture is not { IsDisposed: false } source ||
            destinationResource?.BackendTexture is not { IsDisposed: false } destination)
        {
            return;
        }

        destination.CopyFrom(source);
        destinationResource.MarkBackendContentsChanged();
        SubmittedCopyCount++;
    }

    private void ExecuteGpuBackedResolveTextureCommand(ProGPU.Backend.WgpuContext context, ProGpuDirectXCommand command)
    {
        var destinationResource = command.DestinationTexture;
        if (command.SourceTexture is not { } sourceResource ||
            destinationResource is null ||
            command.Resolve is not { } resolve)
        {
            return;
        }

        var source = sourceResource.GetBackendTextureForSubresource(resolve.SourceSubresource);
        var destination = destinationResource.GetBackendTextureForSubresource(resolve.DestinationSubresource);
        if (source is not { IsDisposed: false, TexturePtr: not null } ||
            destination is not { IsDisposed: false, TexturePtr: not null })
        {
            return;
        }

        var labelPtr = SilkMarshal.StringToPtr("ProGPU DirectX ResolveTexture Encoder");
        TextureView* sourceView = null;
        TextureView* destinationView = null;
        CommandEncoder* encoder = null;
        RenderPassEncoder* pass = null;
        CommandBuffer* commandBuffer = null;
        try
        {
            sourceView = CreateResolveTextureView(
                context,
                source.TexturePtr,
                sourceResource.Descriptor,
                resolve.SourceSubresource,
                sourceResource.GetNativeArrayLayerForSubresource(resolve.SourceSubresource),
                "ProGPU DirectX Resolve Source");
            destinationView = CreateResolveTextureView(
                context,
                destination.TexturePtr,
                destinationResource.Descriptor,
                resolve.DestinationSubresource,
                destinationResource.GetNativeArrayLayerForSubresource(resolve.DestinationSubresource),
                "ProGPU DirectX Resolve Destination");

            var encoderDesc = new CommandEncoderDescriptor { Label = (byte*)labelPtr };
            encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &encoderDesc);
            if (encoder == null)
            {
                return;
            }

            var colorAttachment = new RenderPassColorAttachment
            {
                View = sourceView,
                ResolveTarget = destinationView,
                LoadOp = LoadOp.Load,
                StoreOp = StoreOp.Store,
                ClearValue = new Silk.NET.WebGPU.Color()
            };

            var passDesc = new RenderPassDescriptor
            {
                ColorAttachmentCount = 1,
                ColorAttachments = &colorAttachment
            };

            pass = context.Api.CommandEncoderBeginRenderPass(encoder, &passDesc);
            if (pass == null)
            {
                return;
            }

            context.Api.RenderPassEncoderEnd(pass);
            context.Api.RenderPassEncoderRelease(pass);
            pass = null;

            var commandBufferDesc = new CommandBufferDescriptor();
            commandBuffer = context.Api.CommandEncoderFinish(encoder, &commandBufferDesc);
            if (commandBuffer != null)
            {
                context.Submit(1, &commandBuffer);
                destinationResource.MarkBackendContentsChanged();
                SubmittedResolveCount++;
            }
        }
        finally
        {
            if (commandBuffer != null)
            {
                context.Api.CommandBufferRelease(commandBuffer);
            }

            if (pass != null)
            {
                context.Api.RenderPassEncoderRelease(pass);
            }

            if (encoder != null)
            {
                context.Api.CommandEncoderRelease(encoder);
            }

            if (destinationView != null)
            {
                context.Api.TextureViewRelease(destinationView);
            }

            if (sourceView != null)
            {
                context.Api.TextureViewRelease(sourceView);
            }

            SilkMarshal.Free(labelPtr);
        }
    }

    private static TextureView* CreateResolveTextureView(
        ProGPU.Backend.WgpuContext context,
        Texture* texture,
        DxTexture2DDescriptor descriptor,
        uint subresource,
        uint nativeArrayLayer,
        string label)
    {
        var subresourceInfo = GetTexture2DSubresourceInfo(descriptor, subresource);
        var labelPtr = SilkMarshal.StringToPtr(label);
        try
        {
            var viewDesc = new TextureViewDescriptor
            {
                Label = (byte*)labelPtr,
                Format = ProGpuDirectXFormatConverter.ToTextureFormat(descriptor.Format),
                Dimension = TextureViewDimension.Dimension2D,
                BaseMipLevel = subresourceInfo.MipLevel,
                MipLevelCount = 1,
                BaseArrayLayer = nativeArrayLayer,
                ArrayLayerCount = 1,
                Aspect = TextureAspect.All
            };

            var view = context.Api.TextureCreateView(texture, &viewDesc);
            if (view == null)
            {
                throw new InvalidOperationException($"Failed to create DirectX resolve texture view for subresource {subresource}.");
            }

            return view;
        }
        finally
        {
            SilkMarshal.Free(labelPtr);
        }
    }

    private void ExecuteGpuBackedClearDepthStencilCommand(ProGPU.Backend.WgpuContext context, ProGpuDirectXCommand command)
    {
        var texture = command.DepthStencilView is { } depthStencilResourceView
            ? depthStencilResourceView.Texture?.GetBackendTexture(depthStencilResourceView.Descriptor.FirstArraySlice)
            : command.Texture?.BackendTexture;
        if (texture is not { IsDisposed: false })
        {
            return;
        }

        var depthStencilView = command.DepthStencilView is { HasBackendTextureView: true } depthView
            ? depthView.BackendTextureView
            : texture.ViewPtr;
        if (depthStencilView is null)
        {
            return;
        }

        var depthFormat = command.DepthStencilView?.Format ??
            command.Texture?.Descriptor.Format ??
            DxResourceFormat.D24UnormS8UInt;
        var hasStencil = ProGpuDirectXFormatConverter.HasStencilAspect(depthFormat);
        var clearDepth = (command.DepthStencilClearFlags & DxDepthStencilClearFlags.Depth) != 0;
        var clearStencil = hasStencil && (command.DepthStencilClearFlags & DxDepthStencilClearFlags.Stencil) != 0;
        var labelPtr = SilkMarshal.StringToPtr("ProGPU DirectX ClearDepthStencil Encoder");
        CommandEncoder* encoder = null;
        RenderPassEncoder* pass = null;
        CommandBuffer* commandBuffer = null;
        try
        {
            var encoderDesc = new CommandEncoderDescriptor { Label = (byte*)labelPtr };
            encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &encoderDesc);
            if (encoder == null)
            {
                return;
            }

            var depthAttachment = new RenderPassDepthStencilAttachment
            {
                View = depthStencilView,
                DepthLoadOp = clearDepth ? LoadOp.Clear : LoadOp.Load,
                DepthStoreOp = StoreOp.Store,
                DepthClearValue = command.Color.R,
                DepthReadOnly = false,
                StencilLoadOp = hasStencil ? (clearStencil ? LoadOp.Clear : LoadOp.Load) : LoadOp.Undefined,
                StencilStoreOp = hasStencil ? StoreOp.Store : StoreOp.Undefined,
                StencilClearValue = hasStencil
                    ? checked((uint)Math.Clamp((int)MathF.Round(command.Color.G * 255f), 0, 255))
                    : 0u,
                StencilReadOnly = !hasStencil
            };

            var passDesc = new RenderPassDescriptor
            {
                ColorAttachmentCount = 0,
                ColorAttachments = null,
                DepthStencilAttachment = &depthAttachment
            };

            pass = context.Api.CommandEncoderBeginRenderPass(encoder, &passDesc);
            if (pass != null)
            {
                context.Api.RenderPassEncoderEnd(pass);
                context.Api.RenderPassEncoderRelease(pass);
                pass = null;
            }

            var commandBufferDesc = new CommandBufferDescriptor();
            commandBuffer = context.Api.CommandEncoderFinish(encoder, &commandBufferDesc);
            if (commandBuffer != null)
            {
                context.Submit(1, &commandBuffer);
                command.Texture?.MarkBackendContentsChanged();
                SubmittedClearCount++;
            }
        }
        finally
        {
            if (commandBuffer != null)
            {
                context.Api.CommandBufferRelease(commandBuffer);
            }

            if (pass != null)
            {
                context.Api.RenderPassEncoderRelease(pass);
            }

            if (encoder != null)
            {
                context.Api.CommandEncoderRelease(encoder);
            }

            SilkMarshal.Free(labelPtr);
        }
    }

    private ProGpuDirectXGraphicsPipeline? TryPeekEffectiveGraphicsPipeline(ProGpuDirectXCommand command)
    {
        if (command.GraphicsPipeline is null &&
            (command.VertexShader is not { HasBackendShaderModule: true } ||
             (command.PixelShader is not null && !command.PixelShader.HasBackendShaderModule)))
        {
            return null;
        }

        try
        {
            return GetOrCreateEffectiveGraphicsPipeline(command);
        }
        catch
        {
            return null;
        }
    }

    private ProGpuDirectXGraphicsPipeline GetOrCreateEffectiveGraphicsPipeline(ProGpuDirectXCommand command)
    {
        if (command.GraphicsPipeline is not { } basePipeline)
        {
            return GetOrCreateStatefulGraphicsPipeline(command);
        }

        var baseDescriptor = basePipeline.Descriptor;
        var topology = command.Topology == DxPrimitiveTopology.Undefined
            ? baseDescriptor.Topology
            : command.Topology;
        var stripIndexFormat = topology is DxPrimitiveTopology.LineStrip or DxPrimitiveTopology.TriangleStrip
            ? baseDescriptor.StripIndexFormat ?? (command.IndexBuffer is not null ? command.IndexFormat : null)
            : baseDescriptor.StripIndexFormat;
        var blendState = command.BlendState ?? baseDescriptor.BlendState;
        var depthStencilState = command.DepthStencilState ?? baseDescriptor.DepthStencilState;
        var rasterizerState = command.RasterizerState ?? baseDescriptor.RasterizerState;
        var sampleMask = command.SampleMask ?? baseDescriptor.SampleMask;

        if (topology == baseDescriptor.Topology &&
            stripIndexFormat == baseDescriptor.StripIndexFormat &&
            sampleMask == baseDescriptor.SampleMask &&
            EqualityComparer<DxBlendStateDescriptor>.Default.Equals(blendState, baseDescriptor.BlendState) &&
            EqualityComparer<DxDepthStencilStateDescriptor>.Default.Equals(depthStencilState, baseDescriptor.DepthStencilState) &&
            EqualityComparer<DxRasterizerStateDescriptor>.Default.Equals(rasterizerState, baseDescriptor.RasterizerState))
        {
            return basePipeline;
        }

        var key = new DynamicGraphicsPipelineKey(
            basePipeline,
            topology,
            stripIndexFormat,
            blendState,
            depthStencilState,
            rasterizerState,
            sampleMask);
        if (_dynamicGraphicsPipelines.TryGetValue(key, out var cachedPipeline))
        {
            return cachedPipeline;
        }

        EvictOldestIfNeeded(_dynamicGraphicsPipelines, MaxDynamicPipelineCacheEntries);
        var dynamicPipeline = _device.CreateGraphicsPipeline(baseDescriptor with
        {
            Topology = topology,
            StripIndexFormat = stripIndexFormat,
            BlendState = blendState,
            DepthStencilState = depthStencilState,
            RasterizerState = rasterizerState,
            SampleMask = sampleMask,
            Label = $"{baseDescriptor.Label} DynamicState"
        });
        _dynamicGraphicsPipelines.Add(key, dynamicPipeline);
        return dynamicPipeline;
    }

    private ProGpuDirectXGraphicsPipeline GetOrCreateStatefulGraphicsPipeline(ProGpuDirectXCommand command)
    {
        if (command.VertexShader is not { } vertexShader)
        {
            throw new InvalidOperationException("GPU-backed DirectX draw requires a graphics pipeline or a bound vertex shader.");
        }

        var topology = command.Topology == DxPrimitiveTopology.Undefined
            ? DxPrimitiveTopology.TriangleList
            : command.Topology;
        var stripIndexFormat = topology is DxPrimitiveTopology.LineStrip or DxPrimitiveTopology.TriangleStrip &&
            command.IndexBuffer is not null
            ? command.IndexFormat
            : (DxIndexFormat?)null;
        var blendState = command.BlendState ?? new DxBlendStateDescriptor();
        var depthStencilState = command.DepthStencilState ?? new DxDepthStencilStateDescriptor();
        var rasterizerState = command.RasterizerState ?? new DxRasterizerStateDescriptor();
        var sampleMask = command.SampleMask ?? 0xFFFFFFFFu;

        IReadOnlyList<DxResourceFormat>? mrtFormats = null;
        DxResourceFormat primaryFormat = DxResourceFormat.Unknown;
        uint sampleCount = 1u;
        if (command.RenderTargetViews is { Count: > 0 } mrtViews)
        {
            var formats = new DxResourceFormat[Math.Min(8, mrtViews.Count)];
            for (var i = 0; i < formats.Length; i++)
            {
                var rtv = mrtViews[i];
                formats[i] = rtv?.Format ?? rtv?.Texture?.Descriptor.Format ?? DxResourceFormat.R8G8B8A8Unorm;
                if (i == 0 && rtv?.Texture is { } firstTex)
                {
                    sampleCount = firstTex.Descriptor.SampleCount;
                }
            }

            mrtFormats = formats;
            primaryFormat = formats[0];
        }
        else if (command.RenderTargetView is { } singleRtv)
        {
            primaryFormat = singleRtv.Format;
            sampleCount = singleRtv.Texture?.Descriptor.SampleCount ?? 1u;
        }
        else if (command.Texture is { } rtTex)
        {
            primaryFormat = rtTex.Descriptor.Format;
            sampleCount = rtTex.Descriptor.SampleCount;
        }

        var depthFormat = command.DepthStencilView?.Format ??
            command.DepthStencilTexture?.Descriptor.Format ??
            DxResourceFormat.Unknown;
        if (command.PixelShader is null && command.DepthStencilTexture is { } dsTex)
        {
            sampleCount = dsTex.Descriptor.SampleCount;
        }

        var mrtKey = mrtFormats is { Count: > 0 } ? string.Join(",", mrtFormats) : primaryFormat.ToString();
        var cacheKey = string.Join(
            "|",
            vertexShader.SourceHash,
            vertexShader.EntryPoint,
            command.PixelShader?.SourceHash ?? "no-ps",
            command.PixelShader?.EntryPoint ?? "no-ps",
            command.InputLayout?.LayoutKey ?? "no-layout",
            topology,
            stripIndexFormat?.ToString() ?? "no-strip",
            mrtKey,
            depthFormat,
            sampleCount,
            sampleMask,
            blendState,
            depthStencilState,
            rasterizerState);
        if (_statefulGraphicsPipelines.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        EvictOldestIfNeeded(_statefulGraphicsPipelines, MaxDynamicPipelineCacheEntries);
        var pipeline = _device.CreateGraphicsPipeline(new DxGraphicsPipelineDescriptor
        {
            VertexShader = vertexShader,
            PixelShader = command.PixelShader,
            InputLayout = command.InputLayout,
            Topology = topology,
            StripIndexFormat = stripIndexFormat,
            RenderTargetFormat = primaryFormat,
            RenderTargetFormats = mrtFormats,
            DepthStencilFormat = depthFormat,
            SampleCount = sampleCount,
            SampleMask = sampleMask,
            BlendState = blendState,
            DepthStencilState = depthStencilState,
            RasterizerState = rasterizerState,
            Label = "ProGPU DirectX Stateful Graphics Pipeline"
        });
        _statefulGraphicsPipelines.Add(cacheKey, pipeline);
        return pipeline;
    }

    private static void EvictOldestIfNeeded<TKey, TValue>(Dictionary<TKey, TValue> cache, int maxEntries)
        where TKey : notnull
        where TValue : IDisposable
    {
        if (cache.Count < maxEntries)
        {
            return;
        }

        using var enumerator = cache.GetEnumerator();
        if (enumerator.MoveNext())
        {
            var oldestKey = enumerator.Current.Key;
            var oldestValue = enumerator.Current.Value;
            cache.Remove(oldestKey);
            oldestValue.Dispose();
        }
    }

    private void ExecuteGpuBackedRenderPassBatch(
        ProGPU.Backend.WgpuContext context,
        IReadOnlyList<ProGpuDirectXCommand>? clears,
        IReadOnlyList<ProGpuDirectXCommand> draws)
    {
        var pipelines = new ProGpuDirectXGraphicsPipeline[draws.Count];
        for (var i = 0; i < draws.Count; i++)
        {
            var resolved = GetOrCreateEffectiveGraphicsPipeline(draws[i]);
            if (!resolved.HasBackendPipeline)
            {
                throw new InvalidOperationException("GPU-backed DirectX draw requires a backend graphics pipeline.");
            }

            pipelines[i] = resolved;
        }

        var firstDraw = draws[0];
        var firstPipeline = pipelines[0];
        var usesColorTarget = firstPipeline.Descriptor.PixelShader is not null;

        var colorViews = stackalloc TextureView*[8];
        var colorResources = new ProGpuDirectXTexture2D?[8];
        var colorCount = 0;
        uint targetWidth = 0;
        uint targetHeight = 0;

        if (usesColorTarget)
        {
            if (firstDraw.RenderTargetViews is { Count: > 0 } mrtViews)
            {
                var limit = Math.Min(8, mrtViews.Count);
                for (var t = 0; t < limit; t++)
                {
                    var rtv = mrtViews[t];
                    var gpuTex = rtv?.Texture?.GetBackendTexture(rtv.Descriptor.FirstArraySlice);
                    var viewPtr = rtv is { HasBackendTextureView: true }
                        ? rtv.BackendTextureView
                        : gpuTex?.ViewPtr;
                    if (gpuTex is not { IsDisposed: false } || viewPtr is null)
                    {
                        throw new InvalidOperationException($"GPU-backed DirectX MRT draw requires a backend texture view for render target slot {t}.");
                    }

                    colorViews[colorCount] = viewPtr;
                    colorResources[colorCount] = rtv!.Texture;
                    if (colorCount == 0)
                    {
                        targetWidth = gpuTex.Width;
                        targetHeight = gpuTex.Height;
                    }

                    colorCount++;
                }
            }
            else
            {
                var renderView = firstDraw.RenderTargetView;
                var renderTarget = renderView?.Texture?.GetBackendTexture(renderView.Descriptor.FirstArraySlice) ??
                    firstDraw.Texture?.BackendTexture;
                var renderTargetView = renderView is { HasBackendTextureView: true }
                    ? renderView.BackendTextureView
                    : renderTarget?.ViewPtr;
                if (renderTarget is not { IsDisposed: false } || renderTargetView is null)
                {
                    throw new InvalidOperationException("GPU-backed DirectX draw requires a render target with a backend texture view.");
                }

                colorViews[0] = renderTargetView;
                colorResources[0] = renderView?.Texture ?? firstDraw.Texture;
                targetWidth = renderTarget.Width;
                targetHeight = renderTarget.Height;
                colorCount = 1;
            }
        }

        RenderPassDepthStencilAttachment depthAttachment = default;
        var depthView = firstDraw.DepthStencilView;
        var depthResource = depthView?.Texture ?? firstDraw.DepthStencilTexture;
        var depthTexture = depthView?.Texture?.GetBackendTexture(depthView.Descriptor.FirstArraySlice) ??
            firstDraw.DepthStencilTexture?.BackendTexture;
        var depthStencilView = depthView is { HasBackendTextureView: true }
            ? depthView.BackendTextureView
            : depthTexture?.ViewPtr;
        var hasDepthAttachment = depthTexture is { IsDisposed: false } && depthStencilView is not null;
        var usesDepthStencil = firstPipeline.Descriptor.DepthStencilFormat != DxResourceFormat.Unknown &&
            (firstPipeline.Descriptor.DepthStencilState.DepthEnable ||
                firstPipeline.Descriptor.DepthStencilState.StencilEnable);
        if (usesDepthStencil && !hasDepthAttachment)
        {
            throw new InvalidOperationException("GPU-backed DirectX draw requires a backend depth-stencil texture for depth-enabled pipelines.");
        }

        ProGpuDirectXCommand? depthClearCmd = null;
        if (clears is not null)
        {
            for (var c = 0; c < clears.Count; c++)
            {
                if (clears[c].Kind == ProGpuDirectXCommandKind.ClearDepthStencil)
                {
                    depthClearCmd = clears[c];
                    break;
                }
            }
        }

        if (usesDepthStencil && hasDepthAttachment)
        {
            var hasStencil = ProGpuDirectXFormatConverter.HasStencilAspect(firstPipeline.Descriptor.DepthStencilFormat);
            var clearDepth = depthClearCmd is not null &&
                (depthClearCmd.DepthStencilClearFlags & DxDepthStencilClearFlags.Depth) != 0;
            var clearStencil = hasStencil &&
                depthClearCmd is not null &&
                (depthClearCmd.DepthStencilClearFlags & DxDepthStencilClearFlags.Stencil) != 0;
            var usesStencil = hasStencil &&
                (firstPipeline.Descriptor.DepthStencilState.StencilEnable || clearStencil);
            depthAttachment = new RenderPassDepthStencilAttachment
            {
                View = depthStencilView,
                DepthLoadOp = clearDepth ? LoadOp.Clear : LoadOp.Load,
                DepthStoreOp = StoreOp.Store,
                DepthClearValue = depthClearCmd is not null ? depthClearCmd.Color.R : 1f,
                DepthReadOnly = false,
                StencilLoadOp = usesStencil ? (clearStencil ? LoadOp.Clear : LoadOp.Load) : LoadOp.Undefined,
                StencilStoreOp = usesStencil ? StoreOp.Store : StoreOp.Undefined,
                StencilClearValue = clearStencil
                    ? checked((uint)Math.Clamp((int)MathF.Round(depthClearCmd!.Color.G * 255f), 0, 255))
                    : 0u,
                StencilReadOnly = !usesStencil
            };
        }

        if (!usesColorTarget)
        {
            targetWidth = depthTexture?.Width ?? 0;
            targetHeight = depthTexture?.Height ?? 0;
        }

        if (targetWidth == 0 || targetHeight == 0)
        {
            throw new InvalidOperationException("GPU-backed DirectX draw requires a color or depth-stencil render target.");
        }

        var labelPtr = SilkMarshal.StringToPtr("ProGPU DirectX Draw Encoder");
        CommandEncoder* encoder = null;
        RenderPassEncoder* pass = null;
        CommandBuffer* commandBuffer = null;
        try
        {
            var encoderDesc = new CommandEncoderDescriptor { Label = (byte*)labelPtr };
            encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &encoderDesc);
            if (encoder == null)
            {
                return;
            }

            var colorAttachments = stackalloc RenderPassColorAttachment[Math.Max(1, colorCount)];
            for (var c = 0; c < colorCount; c++)
            {
                var loadOp = LoadOp.Load;
                var clearValue = new Silk.NET.WebGPU.Color();
                if (clears is not null)
                {
                    for (var k = 0; k < clears.Count; k++)
                    {
                        var clr = clears[k];
                        if (clr.Kind == ProGpuDirectXCommandKind.ClearRenderTarget &&
                            ResolveClearColorView(clr) == colorViews[c])
                        {
                            loadOp = LoadOp.Clear;
                            clearValue = new Silk.NET.WebGPU.Color
                            {
                                R = clr.Color.R,
                                G = clr.Color.G,
                                B = clr.Color.B,
                                A = clr.Color.A
                            };
                            break;
                        }
                    }
                }

                colorAttachments[c] = new RenderPassColorAttachment
                {
                    View = colorViews[c],
                    ResolveTarget = null,
                    LoadOp = loadOp,
                    StoreOp = StoreOp.Store,
                    ClearValue = clearValue
                };
            }

            var passDesc = new RenderPassDescriptor
            {
                ColorAttachmentCount = (uint)colorCount,
                ColorAttachments = colorCount > 0 ? colorAttachments : null,
                DepthStencilAttachment = usesDepthStencil && hasDepthAttachment ? &depthAttachment : null
            };

            pass = context.Api.CommandEncoderBeginRenderPass(encoder, &passDesc);
            if (pass == null)
            {
                return;
            }

            for (var drawIndex = 0; drawIndex < draws.Count; drawIndex++)
            {
                var command = draws[drawIndex];
                var pipeline = pipelines[drawIndex];
                ApplyRenderState(context, pass, command, pipeline, targetWidth, targetHeight);
                if (pipeline.Descriptor.DepthStencilState.StencilEnable)
                {
                    context.Api.RenderPassEncoderSetStencilReference(
                        pass,
                        pipeline.Descriptor.DepthStencilState.StencilReference);
                }

                BindVertexBuffersForDraw(context, pass, command, pipeline);

                if (pipeline.UsesFragmentFrontFacingEmulation)
                {
                    if (pipeline.FrontFacingFrontPipeline != null)
                    {
                        ExecuteGpuBackedDrawPass(
                            context,
                            pass,
                            command,
                            pipeline,
                            pipeline.FrontFacingFrontPipeline);
                    }

                    if (pipeline.FrontFacingBackPipeline != null)
                    {
                        ExecuteGpuBackedDrawPass(
                            context,
                            pass,
                            command,
                            pipeline,
                            pipeline.FrontFacingBackPipeline);
                    }
                }
                else
                {
                    ExecuteGpuBackedDrawPass(
                        context,
                        pass,
                        command,
                        pipeline,
                        pipeline.BackendPipeline);
                }
            }

            context.Api.RenderPassEncoderEnd(pass);
            context.Api.RenderPassEncoderRelease(pass);
            pass = null;

            var commandBufferDesc = new CommandBufferDescriptor();
            commandBuffer = context.Api.CommandEncoderFinish(encoder, &commandBufferDesc);
            if (commandBuffer != null)
            {
                context.Submit(1, &commandBuffer);
                for (var c = 0; c < colorCount; c++)
                {
                    colorResources[c]?.MarkBackendContentsChanged();
                }

                if (usesDepthStencil && hasDepthAttachment)
                {
                    depthResource?.MarkBackendContentsChanged();
                }

                var clearCount = (ulong)(clears?.Count ?? 0);
                SubmittedClearCount += clearCount;
                SubmittedDrawCount += (ulong)draws.Count;
                if (clearCount + (ulong)draws.Count > 1)
                {
                    SubmittedCoalescedPassCount++;
                }
            }
        }
        finally
        {
            if (commandBuffer != null)
            {
                context.Api.CommandBufferRelease(commandBuffer);
            }

            if (pass != null)
            {
                context.Api.RenderPassEncoderRelease(pass);
            }

            if (encoder != null)
            {
                context.Api.CommandEncoderRelease(encoder);
            }

            SilkMarshal.Free(labelPtr);
        }
    }

    private static void BindVertexBuffersForDraw(
        ProGPU.Backend.WgpuContext context,
        RenderPassEncoder* pass,
        ProGpuDirectXCommand command,
        ProGpuDirectXGraphicsPipeline pipeline)
    {
        if (command.VertexBufferBindings is { Count: > 0 } vertexBufferBindings)
        {
            var slotCount = vertexBufferBindings.Count;
            uint[]? rentedSlots = null;
            Span<uint> sortedSlots = slotCount <= VertexBufferSlotStackLimit
                ? stackalloc uint[slotCount]
                : (rentedSlots = ArrayPool<uint>.Shared.Rent(slotCount)).AsSpan(0, slotCount);

            try
            {
                CopySortedVertexBufferSlots(vertexBufferBindings, sortedSlots);
                for (var i = 0; i < sortedSlots.Length; i++)
                {
                    var slot = sortedSlots[i];
                    if (!pipeline.TryGetBackendVertexBufferSlot(slot, out var backendSlot) ||
                        !vertexBufferBindings.TryGetValue(slot, out var binding))
                    {
                        continue;
                    }

                    if (binding.Buffer.BackendBuffer is not { BufferPtr: not null } buffer)
                    {
                        throw new InvalidOperationException("GPU-backed DirectX draw requires backend vertex buffers.");
                    }

                    var offsetBytes = binding.OffsetBytes;
                    if (offsetBytes >= buffer.Size)
                    {
                        throw new InvalidOperationException("GPU-backed DirectX vertex-buffer binding offset is outside the backend buffer.");
                    }

                    context.Api.RenderPassEncoderSetVertexBuffer(
                        pass,
                        backendSlot,
                        buffer.BufferPtr,
                        offsetBytes,
                        buffer.Size - offsetBytes);
                }
            }
            finally
            {
                if (rentedSlots != null)
                {
                    ArrayPool<uint>.Shared.Return(rentedSlots);
                }
            }
        }
        else if (command.VertexBuffers is { Count: > 0 } vertexBuffers)
        {
            var slotCount = vertexBuffers.Count;
            uint[]? rentedSlots = null;
            Span<uint> sortedSlots = slotCount <= VertexBufferSlotStackLimit
                ? stackalloc uint[slotCount]
                : (rentedSlots = ArrayPool<uint>.Shared.Rent(slotCount)).AsSpan(0, slotCount);

            try
            {
                CopySortedVertexBufferSlots(vertexBuffers, sortedSlots);
                for (var i = 0; i < sortedSlots.Length; i++)
                {
                    var slot = sortedSlots[i];
                    if (!pipeline.TryGetBackendVertexBufferSlot(slot, out var backendSlot) ||
                        !vertexBuffers.TryGetValue(slot, out var vertexBuffer))
                    {
                        continue;
                    }

                    if (vertexBuffer.BackendBuffer is not { BufferPtr: not null } buffer)
                    {
                        throw new InvalidOperationException("GPU-backed DirectX draw requires backend vertex buffers.");
                    }

                    context.Api.RenderPassEncoderSetVertexBuffer(pass, backendSlot, buffer.BufferPtr, 0, buffer.Size);
                }
            }
            finally
            {
                if (rentedSlots != null)
                {
                    ArrayPool<uint>.Shared.Return(rentedSlots);
                }
            }
        }
    }

    private void ExecuteGpuBackedDrawPass(
        ProGPU.Backend.WgpuContext context,
        RenderPassEncoder* pass,
        ProGpuDirectXCommand command,
        ProGpuDirectXGraphicsPipeline pipeline,
        RenderPipeline* renderPipeline)
    {
        context.Api.RenderPassEncoderSetPipeline(pass, renderPipeline);
        var requiredBindings = pipeline.RequiredNativeBindings;
        if (command.BindingSnapshot is { } snapshot && snapshot.HasMatchingEntries(requiredBindings))
        {
            var pipelineBindGroup = GetOrCreateRenderPipelineBindGroup(
                context,
                renderPipeline,
                snapshot,
                requiredBindings);
            context.Api.RenderPassEncoderSetBindGroup(pass, 0, pipelineBindGroup, 0, null);
        }

        var isWireframeTriangleDraw = IsWireframeTriangleDraw(command, pipeline);
        if (TryGetWireframeIndexBuffer(context, command, pipeline, out var wireframeIndexBuffer, out var wireframeBaseVertex, out var wireframeInstanceCount, out var wireframeStartInstance))
        {
            context.Api.RenderPassEncoderSetIndexBuffer(
                pass,
                wireframeIndexBuffer.Buffer.BufferPtr,
                IndexFormat.Uint32,
                0,
                wireframeIndexBuffer.Buffer.Size);

            context.Api.RenderPassEncoderDrawIndexed(
                pass,
                wireframeIndexBuffer.IndexCount,
                wireframeInstanceCount,
                0,
                wireframeBaseVertex,
                wireframeStartInstance);

            SubmittedWireframeDrawCount++;
        }
        else if (isWireframeTriangleDraw && command.Kind is ProGpuDirectXCommandKind.Draw or ProGpuDirectXCommandKind.DrawIndexed)
        {
            // A triangle-list/strip wireframe draw with fewer than one source triangle has no edges.
        }
        else if (command.Kind == ProGpuDirectXCommandKind.DrawIndexed)
        {
            if (command.IndexBuffer?.BackendBuffer is not { BufferPtr: not null } indexBuffer ||
                command.DrawIndexed is null)
            {
                throw new InvalidOperationException("GPU-backed DirectX DrawIndexed requires a backend index buffer.");
            }

            var indexOffset = command.IndexBufferOffsetBytes;
            if (indexOffset >= indexBuffer.Size)
            {
                throw new InvalidOperationException("GPU-backed DirectX index-buffer offset is outside the backend buffer.");
            }

            context.Api.RenderPassEncoderSetIndexBuffer(
                pass,
                indexBuffer.BufferPtr,
                ProGpuDirectXFormatConverter.ToIndexFormat(command.DrawIndexed.IndexFormat),
                indexOffset,
                indexBuffer.Size - indexOffset);

            context.Api.RenderPassEncoderDrawIndexed(
                pass,
                command.DrawIndexed.IndexCount,
                command.DrawIndexed.InstanceCount,
                command.DrawIndexed.StartIndexLocation,
                command.DrawIndexed.BaseVertexLocation,
                command.DrawIndexed.StartInstanceLocation);
        }
        else if (command.Kind == ProGpuDirectXCommandKind.DrawIndirect &&
            command.DrawIndirect is { } drawIndirect)
        {
            if (command.IndirectBuffer?.BackendBuffer is not { BufferPtr: not null } indirectBuffer)
            {
                throw new InvalidOperationException("GPU-backed DirectX DrawIndirect requires a backend indirect arguments buffer.");
            }

            if (context.Api is ProGPU.Backend.IWebGpuRenderPassExtendedApi extendedApi)
            {
                extendedApi.RenderPassEncoderDrawIndirect(
                    pass,
                    indirectBuffer.BufferPtr,
                    drawIndirect.AlignedByteOffsetForArgs);
            }
            else
            {
                Span<byte> argsBytes = stackalloc byte[16];
                command.IndirectBuffer.ReadWriteShadowBytes(argsBytes, checked((uint)drawIndirect.AlignedByteOffsetForArgs));
                var args = MemoryMarshal.Cast<byte, uint>(argsBytes);
                context.Api.RenderPassEncoderDraw(pass, args[0], args[1], args[2], args[3]);
            }
        }
        else if (command.Kind == ProGpuDirectXCommandKind.DrawIndexedIndirect &&
            command.DrawIndirect is { } drawIndexedIndirect)
        {
            if (command.IndexBuffer?.BackendBuffer is not { BufferPtr: not null } indexBuffer)
            {
                throw new InvalidOperationException("GPU-backed DirectX DrawIndexedIndirect requires a backend index buffer.");
            }

            if (command.IndirectBuffer?.BackendBuffer is not { BufferPtr: not null } indirectBuffer)
            {
                throw new InvalidOperationException("GPU-backed DirectX DrawIndexedIndirect requires a backend indirect arguments buffer.");
            }

            var indexOffset = command.IndexBufferOffsetBytes;
            if (indexOffset >= indexBuffer.Size)
            {
                throw new InvalidOperationException("GPU-backed DirectX index-buffer offset is outside the backend buffer.");
            }

            context.Api.RenderPassEncoderSetIndexBuffer(
                pass,
                indexBuffer.BufferPtr,
                ProGpuDirectXFormatConverter.ToIndexFormat(drawIndexedIndirect.IndexFormat),
                indexOffset,
                indexBuffer.Size - indexOffset);

            if (context.Api is ProGPU.Backend.IWebGpuRenderPassExtendedApi extendedApi)
            {
                extendedApi.RenderPassEncoderDrawIndexedIndirect(
                    pass,
                    indirectBuffer.BufferPtr,
                    drawIndexedIndirect.AlignedByteOffsetForArgs);
            }
            else
            {
                Span<byte> argsBytes = stackalloc byte[20];
                command.IndirectBuffer.ReadWriteShadowBytes(argsBytes, checked((uint)drawIndexedIndirect.AlignedByteOffsetForArgs));
                var args = MemoryMarshal.Cast<byte, uint>(argsBytes);
                context.Api.RenderPassEncoderDrawIndexed(
                    pass,
                    args[0],
                    args[1],
                    args[2],
                    unchecked((int)args[3]),
                    args[4]);
            }
        }
        else if (command.Draw is { } draw)
        {
            context.Api.RenderPassEncoderDraw(
                pass,
                draw.VertexCount,
                draw.InstanceCount,
                draw.StartVertexLocation,
                draw.StartInstanceLocation);
        }
    }

    private BindGroup* GetOrCreateRenderPipelineBindGroup(
        ProGPU.Backend.WgpuContext context,
        RenderPipeline* renderPipeline,
        ProGpuDirectXBindingSnapshot snapshot,
        IReadOnlySet<uint>? requiredNativeBindings)
    {
        var key = new PipelineBindGroupCacheKey(
            IsCompute: false,
            Pipeline: (IntPtr)renderPipeline,
            BindingKey: snapshot.BuildFilteredBackendBindingKey(requiredNativeBindings));

        if (_pipelineBindGroupCache.TryGetValue(key, out var cached))
        {
            DrawBindGroupCacheHitCount++;
            return cached.BindGroupPointer;
        }

        var pipelineBindGroupLayout = context.Api.RenderPipelineGetBindGroupLayout(renderPipeline, 0);
        if (pipelineBindGroupLayout == null)
        {
            throw new InvalidOperationException("GPU-backed DirectX draw could not resolve the pipeline bind-group layout.");
        }

        try
        {
            var pipelineBindGroup = snapshot.CreateBackendBindGroupFromLayout(
                context,
                pipelineBindGroupLayout,
                "ProGPU DirectX Draw Pipeline Bindings",
                requiredNativeBindings);
            if (pipelineBindGroup == null)
            {
                throw new InvalidOperationException(
                    $"GPU-backed DirectX draw could not create a pipeline-compatible bind group. Bindings: {snapshot.DescribeEntries()}.");
            }

            DrawBindGroupCacheMissCount++;
            AddCachedPipelineBindGroup(context, key, pipelineBindGroup);
            return pipelineBindGroup;
        }
        finally
        {
            context.Api.BindGroupLayoutRelease(pipelineBindGroupLayout);
        }
    }

    private static void ApplyRenderState(
        ProGPU.Backend.WgpuContext context,
        RenderPassEncoder* pass,
        ProGpuDirectXCommand command,
        ProGpuDirectXGraphicsPipeline pipeline,
        uint targetWidth,
        uint targetHeight)
    {
        var viewport = command.Viewport.Width > 0 && command.Viewport.Height > 0
            ? command.Viewport
            : new DxViewport(0, 0, targetWidth, targetHeight);

        context.Api.RenderPassEncoderSetViewport(
            pass,
            viewport.X,
            viewport.Y,
            viewport.Width,
            viewport.Height,
            viewport.MinDepth,
            viewport.MaxDepth);

        if (pipeline.Descriptor.RasterizerState.ScissorEnable &&
            command.Rect.Width > 0 &&
            command.Rect.Height > 0)
        {
            var (scissorX, scissorY, scissorWidth, scissorHeight) = ClampScissorRect(
                command.Rect,
                targetWidth,
                targetHeight);
            context.Api.RenderPassEncoderSetScissorRect(
                pass,
                scissorX,
                scissorY,
                scissorWidth,
                scissorHeight);
        }
        else
        {
            context.Api.RenderPassEncoderSetScissorRect(pass, 0, 0, targetWidth, targetHeight);
        }

        if (command.BlendFactor is { } blendFactor &&
            context.Api is ProGPU.Backend.IWebGpuRenderPassExtendedApi extendedApi)
        {
            var blendColor = new Silk.NET.WebGPU.Color
            {
                R = blendFactor.R,
                G = blendFactor.G,
                B = blendFactor.B,
                A = blendFactor.A
            };
            extendedApi.RenderPassEncoderSetBlendConstant(pass, &blendColor);
        }
    }

    internal static (uint X, uint Y, uint Width, uint Height) ClampScissorRect(
        DxRect rect,
        uint targetWidth,
        uint targetHeight)
    {
        var clampedLeft = Math.Clamp((long)rect.X, 0L, targetWidth);
        var clampedTop = Math.Clamp((long)rect.Y, 0L, targetHeight);
        var clampedRight = Math.Clamp((long)rect.X + rect.Width, clampedLeft, targetWidth);
        var clampedBottom = Math.Clamp((long)rect.Y + rect.Height, clampedTop, targetHeight);
        return (
            checked((uint)clampedLeft),
            checked((uint)clampedTop),
            checked((uint)(clampedRight - clampedLeft)),
            checked((uint)(clampedBottom - clampedTop)));
    }

    private bool TryGetWireframeIndexBuffer(
        ProGPU.Backend.WgpuContext context,
        ProGpuDirectXCommand command,
        ProGpuDirectXGraphicsPipeline pipeline,
        out WireframeIndexCacheEntry entry,
        out int baseVertexLocation,
        out uint instanceCount,
        out uint startInstanceLocation)
    {
        entry = null!;
        baseVertexLocation = 0;
        instanceCount = 1;
        startInstanceLocation = 0;

        var descriptor = pipeline.Descriptor;
        if (descriptor.RasterizerState.FillMode != DxFillMode.Wireframe ||
            descriptor.Topology is not (DxPrimitiveTopology.TriangleList or DxPrimitiveTopology.TriangleStrip))
        {
            return false;
        }

        uint[] lineIndices;
        WireframeIndexCacheKey key;
        if (command.Draw is { } draw)
        {
            key = new WireframeIndexCacheKey(
                SourceIndexBuffer: null,
                SourceGeneration: 0,
                IsIndexed: false,
                Topology: descriptor.Topology,
                SourceIndexFormat: DxIndexFormat.UInt32,
                Count: draw.VertexCount,
                StartLocation: 0);
            baseVertexLocation = checked((int)draw.StartVertexLocation);
            instanceCount = draw.InstanceCount;
            startInstanceLocation = draw.StartInstanceLocation;
            if (_wireframeIndexBuffers.TryGetValue(key, out entry!))
            {
                return true;
            }

            lineIndices = CreateWireframeLineIndicesForSequentialVertices(descriptor.Topology, draw.VertexCount);
            if (lineIndices.Length == 0)
            {
                return false;
            }
        }
        else if (command.DrawIndexed is { } drawIndexed)
        {
            if (command.IndexBuffer is not { } sourceIndexBuffer)
            {
                throw new InvalidOperationException("GPU-backed DirectX wireframe DrawIndexed requires an index buffer.");
            }

            key = new WireframeIndexCacheKey(
                SourceIndexBuffer: sourceIndexBuffer,
                SourceGeneration: sourceIndexBuffer.Generation,
                IsIndexed: true,
                Topology: descriptor.Topology,
                SourceIndexFormat: drawIndexed.IndexFormat,
                Count: drawIndexed.IndexCount,
                StartLocation: drawIndexed.StartIndexLocation);
            baseVertexLocation = drawIndexed.BaseVertexLocation;
            instanceCount = drawIndexed.InstanceCount;
            startInstanceLocation = drawIndexed.StartInstanceLocation;
            if (_wireframeIndexBuffers.TryGetValue(key, out entry!))
            {
                return true;
            }

            lineIndices = CreateWireframeLineIndicesFromIndexBuffer(
                descriptor.Topology,
                sourceIndexBuffer,
                drawIndexed.IndexFormat,
                drawIndexed.StartIndexLocation,
                drawIndexed.IndexCount);
            if (lineIndices.Length == 0)
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        EvictOldestIfNeeded(_wireframeIndexBuffers, MaxWireframeIndexCacheEntries);
        var buffer = new ProGPU.Backend.GpuBuffer(
            context,
            checked((uint)(lineIndices.Length * sizeof(uint))),
            BufferUsage.Index | BufferUsage.CopyDst,
            "ProGPU DirectX Wireframe Index Buffer");
        buffer.Write(lineIndices);
        entry = new WireframeIndexCacheEntry(buffer, checked((uint)lineIndices.Length));
        _wireframeIndexBuffers.Add(key, entry);

        return true;
    }

    private static bool IsWireframeTriangleDraw(ProGpuDirectXCommand command, ProGpuDirectXGraphicsPipeline pipeline)
    {
        var descriptor = pipeline.Descriptor;
        return descriptor.RasterizerState.FillMode == DxFillMode.Wireframe &&
            descriptor.Topology is DxPrimitiveTopology.TriangleList or DxPrimitiveTopology.TriangleStrip;
    }

    private static uint[] CreateWireframeLineIndicesFromIndexBuffer(
        DxPrimitiveTopology topology,
        ProGpuDirectXBuffer sourceIndexBuffer,
        DxIndexFormat format,
        uint startIndexLocation,
        uint indexCount)
    {
        var sourceIndexCount = checked((int)indexCount);
        var triangleCount = GetWireframeTriangleCount(topology, sourceIndexCount);
        if (triangleCount == 0)
        {
            return [];
        }

        var lineIndices = new uint[checked(triangleCount * 6)];
        var bytesPerIndex = format == DxIndexFormat.UInt16 ? 2u : 4u;
        var offsetBytes = checked(startIndexLocation * bytesPerIndex);
        var sizeInBytes = checked(sourceIndexCount * (int)bytesPerIndex);
        byte[]? rentedBytes = null;
        Span<byte> sourceBytes = sizeInBytes <= WireframeSourceIndexStackByteLimit
            ? stackalloc byte[sizeInBytes]
            : (rentedBytes = ArrayPool<byte>.Shared.Rent(sizeInBytes)).AsSpan(0, sizeInBytes);

        try
        {
            sourceIndexBuffer.ReadWriteShadowBytes(sourceBytes, offsetBytes);
            if (format == DxIndexFormat.UInt16)
            {
                var source = MemoryMarshal.Cast<byte, ushort>(sourceBytes);
                WriteWireframeLineIndices(topology, source, lineIndices);
            }
            else
            {
                var source = MemoryMarshal.Cast<byte, uint>(sourceBytes);
                WriteWireframeLineIndices(topology, source, lineIndices);
            }

            return lineIndices;
        }
        finally
        {
            if (rentedBytes != null)
            {
                ArrayPool<byte>.Shared.Return(rentedBytes);
            }
        }
    }

    private static uint[] CreateWireframeLineIndicesForSequentialVertices(DxPrimitiveTopology topology, uint vertexCount)
    {
        var sourceIndexCount = checked((int)vertexCount);
        var triangleCount = GetWireframeTriangleCount(topology, sourceIndexCount);
        if (triangleCount == 0)
        {
            return [];
        }

        var lineIndices = new uint[checked(triangleCount * 6)];
        var write = 0;
        if (topology == DxPrimitiveTopology.TriangleList)
        {
            for (var i = 0; i + 2 < sourceIndexCount; i += 3)
            {
                WriteTriangleEdges(lineIndices, ref write, (uint)i, (uint)(i + 1), (uint)(i + 2));
            }
        }
        else
        {
            for (var i = 0; i + 2 < sourceIndexCount; i++)
            {
                WriteTriangleEdges(lineIndices, ref write, (uint)i, (uint)(i + 1), (uint)(i + 2));
            }
        }

        return lineIndices;
    }

    private static int GetWireframeTriangleCount(DxPrimitiveTopology topology, int sourceIndexCount)
    {
        return topology switch
        {
            DxPrimitiveTopology.TriangleList => sourceIndexCount / 3,
            DxPrimitiveTopology.TriangleStrip => Math.Max(0, sourceIndexCount - 2),
            _ => 0
        };
    }

    private static uint[] CreateWireframeLineIndices(DxPrimitiveTopology topology, ReadOnlySpan<uint> sourceIndices)
    {
        var triangleCount = GetWireframeTriangleCount(topology, sourceIndices.Length);
        if (triangleCount == 0)
        {
            return [];
        }

        var lineIndices = new uint[checked(triangleCount * 6)];
        WriteWireframeLineIndices(topology, sourceIndices, lineIndices);
        return lineIndices;
    }

    private static void WriteWireframeLineIndices(DxPrimitiveTopology topology, ReadOnlySpan<uint> sourceIndices, uint[] lineIndices)
    {
        var write = 0;
        if (topology == DxPrimitiveTopology.TriangleList)
        {
            for (var i = 0; i + 2 < sourceIndices.Length; i += 3)
            {
                WriteTriangleEdges(lineIndices, ref write, sourceIndices[i], sourceIndices[i + 1], sourceIndices[i + 2]);
            }
        }
        else
        {
            for (var i = 0; i + 2 < sourceIndices.Length; i++)
            {
                WriteTriangleEdges(lineIndices, ref write, sourceIndices[i], sourceIndices[i + 1], sourceIndices[i + 2]);
            }
        }
    }

    private static void WriteWireframeLineIndices(DxPrimitiveTopology topology, ReadOnlySpan<ushort> sourceIndices, uint[] lineIndices)
    {
        var write = 0;
        if (topology == DxPrimitiveTopology.TriangleList)
        {
            for (var i = 0; i + 2 < sourceIndices.Length; i += 3)
            {
                WriteTriangleEdges(lineIndices, ref write, sourceIndices[i], sourceIndices[i + 1], sourceIndices[i + 2]);
            }
        }
        else
        {
            for (var i = 0; i + 2 < sourceIndices.Length; i++)
            {
                WriteTriangleEdges(lineIndices, ref write, sourceIndices[i], sourceIndices[i + 1], sourceIndices[i + 2]);
            }
        }
    }

    private static void WriteTriangleEdges(uint[] destination, ref int offset, uint a, uint b, uint c)
    {
        destination[offset++] = a;
        destination[offset++] = b;
        destination[offset++] = b;
        destination[offset++] = c;
        destination[offset++] = c;
        destination[offset++] = a;
    }

    private ProGpuDirectXComputePipeline GetOrCreateEffectiveComputePipeline(ProGpuDirectXCommand command)
    {
        if (command.ComputePipeline is { } explicitPipeline)
        {
            return explicitPipeline;
        }

        if (command.ComputeShader is not { } computeShader)
        {
            throw new InvalidOperationException("GPU-backed DirectX dispatch requires a compute pipeline or a bound compute shader.");
        }

        var cacheKey = $"{computeShader.SourceHash}|{computeShader.EntryPoint}";
        if (_statefulComputePipelines.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        EvictOldestIfNeeded(_statefulComputePipelines, MaxDynamicPipelineCacheEntries);
        var pipeline = _device.CreateComputePipeline(new DxComputePipelineDescriptor
        {
            ComputeShader = computeShader,
            Label = "ProGPU DirectX Stateful Compute Pipeline"
        });
        _statefulComputePipelines.Add(cacheKey, pipeline);
        return pipeline;
    }

    private void ExecuteGpuBackedDispatchCommand(ProGPU.Backend.WgpuContext context, ProGpuDirectXCommand command)
    {
        var pipeline = GetOrCreateEffectiveComputePipeline(command);
        if (pipeline.BackendPipeline == null)
        {
            throw new InvalidOperationException("GPU-backed DirectX dispatch requires a backend compute pipeline.");
        }

        var isIndirect = command.Kind == ProGpuDirectXCommandKind.DispatchIndirect;
        if (!isIndirect && command.Dispatch is null)
        {
            return;
        }

        if (isIndirect &&
            (command.DispatchIndirect is null ||
             command.IndirectBuffer?.BackendBuffer is not { BufferPtr: not null }))
        {
            throw new InvalidOperationException("GPU-backed DirectX DispatchIndirect requires a backend indirect arguments buffer.");
        }

        var labelPtr = SilkMarshal.StringToPtr("ProGPU DirectX Dispatch Encoder");
        CommandEncoder* encoder = null;
        ComputePassEncoder* pass = null;
        CommandBuffer* commandBuffer = null;
        try
        {
            var encoderDesc = new CommandEncoderDescriptor { Label = (byte*)labelPtr };
            encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &encoderDesc);
            if (encoder == null)
            {
                return;
            }

            var passDesc = new ComputePassDescriptor();
            pass = context.Api.CommandEncoderBeginComputePass(encoder, &passDesc);
            if (pass == null)
            {
                return;
            }

            context.Api.ComputePassEncoderSetPipeline(pass, pipeline.BackendPipeline);
            var requiredBindings = pipeline.RequiredNativeBindings;
            if (command.BindingSnapshot is { } snapshot && snapshot.HasMatchingEntries(requiredBindings))
            {
                var pipelineBindGroup = GetOrCreateComputePipelineBindGroup(
                    context,
                    pipeline.BackendPipeline,
                    snapshot,
                    requiredBindings);
                context.Api.ComputePassEncoderSetBindGroup(pass, 0, pipelineBindGroup, 0, null);
            }

            if (isIndirect)
            {
                context.Api.ComputePassEncoderDispatchWorkgroupsIndirect(
                    pass,
                    command.IndirectBuffer!.BackendBuffer!.BufferPtr,
                    command.DispatchIndirect!.AlignedByteOffsetForArgs);
            }
            else
            {
                var dispatch = command.Dispatch!;
                context.Api.ComputePassEncoderDispatchWorkgroups(
                    pass,
                    dispatch.ThreadGroupCountX,
                    dispatch.ThreadGroupCountY,
                    dispatch.ThreadGroupCountZ);
            }

            context.Api.ComputePassEncoderEnd(pass);
            context.Api.ComputePassEncoderRelease(pass);
            pass = null;

            var commandBufferDesc = new CommandBufferDescriptor();
            commandBuffer = context.Api.CommandEncoderFinish(encoder, &commandBufferDesc);
            if (commandBuffer != null)
            {
                context.Submit(1, &commandBuffer);
                SubmittedDispatchCount++;
            }
        }
        finally
        {
            if (commandBuffer != null)
            {
                context.Api.CommandBufferRelease(commandBuffer);
            }

            if (pass != null)
            {
                context.Api.ComputePassEncoderRelease(pass);
            }

            if (encoder != null)
            {
                context.Api.CommandEncoderRelease(encoder);
            }

            SilkMarshal.Free(labelPtr);
        }
    }

    private BindGroup* GetOrCreateComputePipelineBindGroup(
        ProGPU.Backend.WgpuContext context,
        ComputePipeline* computePipeline,
        ProGpuDirectXBindingSnapshot snapshot,
        IReadOnlySet<uint>? requiredNativeBindings)
    {
        var key = new PipelineBindGroupCacheKey(
            IsCompute: true,
            Pipeline: (IntPtr)computePipeline,
            BindingKey: snapshot.BuildFilteredBackendBindingKey(requiredNativeBindings));

        if (_pipelineBindGroupCache.TryGetValue(key, out var cached))
        {
            DispatchBindGroupCacheHitCount++;
            return cached.BindGroupPointer;
        }

        var pipelineBindGroupLayout = context.Api.ComputePipelineGetBindGroupLayout(computePipeline, 0);
        if (pipelineBindGroupLayout == null)
        {
            throw new InvalidOperationException("GPU-backed DirectX dispatch could not resolve the pipeline bind-group layout.");
        }

        try
        {
            var pipelineBindGroup = snapshot.CreateBackendBindGroupFromLayout(
                context,
                pipelineBindGroupLayout,
                "ProGPU DirectX Dispatch Pipeline Bindings",
                requiredNativeBindings);
            if (pipelineBindGroup == null)
            {
                throw new InvalidOperationException(
                    $"GPU-backed DirectX dispatch could not create a pipeline-compatible bind group. Bindings: {snapshot.DescribeEntries()}.");
            }

            DispatchBindGroupCacheMissCount++;
            AddCachedPipelineBindGroup(context, key, pipelineBindGroup);
            return pipelineBindGroup;
        }
        finally
        {
            context.Api.BindGroupLayoutRelease(pipelineBindGroupLayout);
        }
    }

    private void AddCachedPipelineBindGroup(
        ProGPU.Backend.WgpuContext context,
        PipelineBindGroupCacheKey key,
        BindGroup* bindGroup)
    {
        _pipelineBindGroupCache[key] = new CachedPipelineBindGroup(bindGroup);
        if (_pipelineBindGroupCache.Count <= MaxPipelineBindGroupCacheEntries)
        {
            return;
        }

        PipelineBindGroupCacheKey? keyToEvict = null;
        var cacheEnumerator = _pipelineBindGroupCache.GetEnumerator();
        while (cacheEnumerator.MoveNext())
        {
            var candidate = cacheEnumerator.Current.Key;
            if (!candidate.Equals(key))
            {
                keyToEvict = candidate;
                break;
            }
        }

        if (keyToEvict is { } evictedKey &&
            _pipelineBindGroupCache.Remove(evictedKey, out var evicted))
        {
            evicted.QueueDisposal(context);
        }
    }

    private void ClearCachedPipelineBindGroupsCore()
    {
        var context = _device.Context;
        var cachedBindGroupEnumerator = _pipelineBindGroupCache.Values.GetEnumerator();
        while (cachedBindGroupEnumerator.MoveNext())
        {
            var cached = cachedBindGroupEnumerator.Current;
            cached.QueueDisposal(context);
        }

        _pipelineBindGroupCache.Clear();
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(ProGpuDirectXDeviceContext));
        }
    }

    private static void ValidateShaderStage(ProGpuDirectXShader? shader, DxShaderStage stage)
    {
        if (shader is not null && shader.Descriptor.Stage != stage)
        {
            throw new ArgumentException($"Expected a {stage} shader.", nameof(shader));
        }
    }

    private static void ValidateTextureCopy(ProGpuDirectXTexture2D destination, ProGpuDirectXTexture2D source)
    {
        if (destination.Width != source.Width || destination.Height != source.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(destination), "Texture copies require matching dimensions.");
        }

        if (destination.Descriptor.Format != source.Descriptor.Format)
        {
            throw new ArgumentException("Texture copies require matching resource formats.", nameof(destination));
        }

        if ((destination.Descriptor.Usage & DxTextureUsage.CopyDestination) == 0)
        {
            throw new ArgumentException("Destination texture was not created with copy-destination usage.", nameof(destination));
        }

        if ((source.Descriptor.Usage & DxTextureUsage.CopySource) == 0)
        {
            throw new ArgumentException("Source texture was not created with copy-source usage.", nameof(source));
        }
    }

    private static void ValidateTextureResolve(
        ProGpuDirectXTexture2D destination,
        ProGpuDirectXTexture2D source,
        uint destinationSubresource,
        uint sourceSubresource,
        DxResourceFormat format)
    {
        var destinationInfo = GetTexture2DSubresourceInfo(destination.Descriptor, destinationSubresource);
        var sourceInfo = GetTexture2DSubresourceInfo(source.Descriptor, sourceSubresource);
        if (destinationInfo.Width != sourceInfo.Width || destinationInfo.Height != sourceInfo.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(destination), "Texture resolves require matching subresource dimensions.");
        }

        if (destination.Descriptor.Format != source.Descriptor.Format)
        {
            throw new ArgumentException("Texture resolves require matching resource formats.", nameof(destination));
        }

        if (format != DxResourceFormat.Unknown && format != source.Descriptor.Format)
        {
            throw new ArgumentException("Texture resolve format must match the source resource format.", nameof(format));
        }

        if (source.Descriptor.SampleCount <= 1)
        {
            throw new ArgumentException("Texture resolve source must be multisampled.", nameof(source));
        }

        if (destination.Descriptor.SampleCount != 1)
        {
            throw new ArgumentException("Texture resolve destination must be single-sampled.", nameof(destination));
        }

        if ((source.Descriptor.Usage & DxTextureUsage.RenderTarget) == 0)
        {
            throw new ArgumentException("Texture resolve source must be a render-target texture.", nameof(source));
        }

        if ((destination.Descriptor.Usage & DxTextureUsage.RenderTarget) == 0)
        {
            throw new ArgumentException("Texture resolve destination must be a render-target texture.", nameof(destination));
        }

        if (ProGpuDirectXFormatConverter.IsDepthFormat(source.Descriptor.Format))
        {
            throw new ArgumentException("Texture resolve currently supports color render-target formats only.", nameof(source));
        }
    }

    private static Texture2DSubresourceInfo GetTexture2DSubresourceInfo(
        DxTexture2DDescriptor descriptor,
        uint subresource)
    {
        var subresourceCount = checked(descriptor.ArraySize * descriptor.MipLevels);
        if (subresource >= subresourceCount)
        {
            throw new ArgumentOutOfRangeException(nameof(subresource), "DirectX texture subresource is outside the texture array/mip range.");
        }

        var mipLevel = subresource % descriptor.MipLevels;
        var arraySlice = subresource / descriptor.MipLevels;
        return new Texture2DSubresourceInfo(
            mipLevel,
            arraySlice,
            GetMipDimension(descriptor.Width, mipLevel),
            GetMipDimension(descriptor.Height, mipLevel));
    }

    private static uint GetMipDimension(uint dimension, uint mipLevel)
    {
        if (mipLevel >= 31)
        {
            return 1;
        }

        var shifted = dimension >> checked((int)mipLevel);
        return Math.Max(1u, shifted);
    }

    private static void CopySortedVertexBufferSlots<TValue>(
        IReadOnlyDictionary<uint, TValue> source,
        Span<uint> slots)
    {
        var write = 0;
        using var sourceEnumerator = source.GetEnumerator();
        while (sourceEnumerator.MoveNext())
        {
            var pair = sourceEnumerator.Current;
            slots[write++] = pair.Key;
        }

        slots.Sort();
    }

    private readonly record struct Texture2DSubresourceInfo(
        uint MipLevel,
        uint ArraySlice,
        uint Width,
        uint Height);

    private void ValidateDrawTargets(ProGpuDirectXGraphicsPipeline? pipeline)
    {
        if (_renderTargetViews.Length > 0)
        {
            for (var i = 0; i < _renderTargetViews.Length; i++)
            {
                if (_renderTargetViews[i]?.Texture is { } rtvTex)
                {
                    ValidateRenderTargetTexture(rtvTex);
                }
            }
        }
        else if (_renderTarget is not null)
        {
            ValidateRenderTargetTexture(_renderTarget);
        }

        if (_depthStencil is not null)
        {
            ValidateDepthStencilTexture(_depthStencil);
        }

        if (!_device.IsGpuBacked || pipeline is null)
        {
            return;
        }

        if (pipeline.Descriptor.PixelShader is not null &&
            _renderTarget is null &&
            _renderTargetViews.Length == 0)
        {
            throw new InvalidOperationException("GPU-backed DirectX draw with a pixel shader requires a render target.");
        }

        var depthStencilState = _depthStencilState ?? pipeline.Descriptor.DepthStencilState;
        if (pipeline.Descriptor.DepthStencilFormat != DxResourceFormat.Unknown &&
            (depthStencilState.DepthEnable || depthStencilState.StencilEnable) &&
            _depthStencil is null)
        {
            throw new InvalidOperationException("GPU-backed DirectX draw with depth or stencil enabled requires a depth-stencil target.");
        }
    }

    private static void ValidateRenderTargetTexture(ProGpuDirectXTexture2D renderTarget)
    {
        if ((renderTarget.Descriptor.Usage & DxTextureUsage.RenderTarget) == 0)
        {
            throw new ArgumentException("Render-target operations require a texture created with render-target usage.", nameof(renderTarget));
        }

        if (ProGpuDirectXFormatConverter.IsDepthFormat(renderTarget.Descriptor.Format))
        {
            throw new ArgumentException("Render-target operations require a color resource format.", nameof(renderTarget));
        }
    }

    private static void ValidateDepthStencilTexture(ProGpuDirectXTexture2D depthStencil)
    {
        if ((depthStencil.Descriptor.Usage & DxTextureUsage.DepthStencil) == 0)
        {
            throw new ArgumentException("Depth-stencil clear requires a texture created with depth-stencil usage.", nameof(depthStencil));
        }

        if (!ProGpuDirectXFormatConverter.IsDepthFormat(depthStencil.Descriptor.Format))
        {
            throw new ArgumentException("Depth-stencil clear requires a depth-stencil resource format.", nameof(depthStencil));
        }
    }

    public void Dispose()
    {
        ClearRecordedCommandResources();
        ClearCachedPipelineBindGroupsCore();
        _vertexBuffers.Clear();
        _vertexBufferBindings.Clear();
        _indexBuffer = null;
        _constantBuffers.Clear();
        _shaderResourceViews.Clear();
        _samplers.Clear();
        _unorderedAccessViews.Clear();
        _stageUnorderedAccessViews.Clear();
        var wireframeIndexBufferEnumerator = _wireframeIndexBuffers.Values.GetEnumerator();
        while (wireframeIndexBufferEnumerator.MoveNext())
        {
            wireframeIndexBufferEnumerator.Current.Dispose();
        }

        _wireframeIndexBuffers.Clear();
        var dynamicGraphicsPipelineEnumerator = _dynamicGraphicsPipelines.Values.GetEnumerator();
        while (dynamicGraphicsPipelineEnumerator.MoveNext())
        {
            dynamicGraphicsPipelineEnumerator.Current.Dispose();
        }

        _dynamicGraphicsPipelines.Clear();
        var statefulGraphicsEnumerator = _statefulGraphicsPipelines.Values.GetEnumerator();
        while (statefulGraphicsEnumerator.MoveNext())
        {
            statefulGraphicsEnumerator.Current.Dispose();
        }

        _statefulGraphicsPipelines.Clear();
        var statefulComputeEnumerator = _statefulComputePipelines.Values.GetEnumerator();
        while (statefulComputeEnumerator.MoveNext())
        {
            statefulComputeEnumerator.Current.Dispose();
        }

        _statefulComputePipelines.Clear();
        _isDisposed = true;
    }
}

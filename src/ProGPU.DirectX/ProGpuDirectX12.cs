using ProGPU.Backend;

namespace ProGPU.DirectX;

public enum Dx12CommandListType
{
    Direct = 0,
    Bundle = 1,
    Compute = 2,
    Copy = 3
}

[Flags]
public enum Dx12ResourceStates
{
    Common = 0,
    VertexAndConstantBuffer = 1 << 0,
    IndexBuffer = 1 << 1,
    RenderTarget = 1 << 2,
    UnorderedAccess = 1 << 3,
    DepthWrite = 1 << 4,
    DepthRead = 1 << 5,
    NonPixelShaderResource = 1 << 6,
    PixelShaderResource = 1 << 7,
    CopyDest = 1 << 10,
    CopySource = 1 << 11,
    Present = 0,
    IndirectArgument = 1 << 9,
    GenericRead = VertexAndConstantBuffer | IndexBuffer | NonPixelShaderResource | PixelShaderResource | IndirectArgument | CopySource
}

public enum Dx12DescriptorHeapType
{
    CbvSrvUav = 0,
    Sampler = 1,
    Rtv = 2,
    Dsv = 3
}

public enum Dx12RootParameterType
{
    DescriptorTable = 0,
    Constants32Bit = 1,
    Cbv = 2,
    Srv = 3,
    Uav = 4
}

public enum Dx12ResourceBarrierType
{
    Transition = 0,
    Aliasing = 1,
    Uav = 2
}

public sealed record Dx12ResourceBarrier
{
    public required Dx12ResourceBarrierType Type { get; init; }
    public object? Resource { get; init; }
    public object? AfterResource { get; init; }
    public Dx12ResourceStates StateBefore { get; init; }
    public Dx12ResourceStates StateAfter { get; init; }

    public static Dx12ResourceBarrier Transition(
        object resource,
        Dx12ResourceStates stateBefore,
        Dx12ResourceStates stateAfter)
    {
        ArgumentNullException.ThrowIfNull(resource);
        return new Dx12ResourceBarrier
        {
            Type = Dx12ResourceBarrierType.Transition,
            Resource = resource,
            StateBefore = stateBefore,
            StateAfter = stateAfter
        };
    }

    public static Dx12ResourceBarrier Uav(object? resource = null)
    {
        return new Dx12ResourceBarrier
        {
            Type = Dx12ResourceBarrierType.Uav,
            Resource = resource
        };
    }

    public static Dx12ResourceBarrier Aliasing(object? resourceBefore = null, object? resourceAfter = null)
    {
        return new Dx12ResourceBarrier
        {
            Type = Dx12ResourceBarrierType.Aliasing,
            Resource = resourceBefore,
            AfterResource = resourceAfter
        };
    }
}

public sealed record Dx12RootParameter
{
    public required Dx12RootParameterType ParameterType { get; init; }
    public uint ShaderRegister { get; init; }
    public uint RegisterSpace { get; init; }
    public uint DescriptorCount { get; init; } = 1;
    public DxShaderStageFlags ShaderVisibility { get; init; } = DxShaderStageFlags.All;
    public ProGpuDirectXBindingKind DescriptorBindingKind { get; init; } = ProGpuDirectXBindingKind.ShaderResourceView;
}

public sealed record Dx12RootSignatureDescriptor
{
    public IReadOnlyList<Dx12RootParameter> Parameters { get; init; } = Array.Empty<Dx12RootParameter>();
    public string? Label { get; init; }
}

public sealed record Dx12DescriptorHeapDescriptor
{
    public required Dx12DescriptorHeapType Type { get; init; }
    public required uint NumDescriptors { get; init; }
    public bool ShaderVisible { get; init; }
    public string? Label { get; init; }
}

public readonly record struct Dx12CpuDescriptorHandle(long HeapId, uint Index)
{
    public bool IsValid => HeapId != 0;
}

public readonly record struct Dx12GpuDescriptorHandle(long HeapId, uint Index)
{
    public bool IsValid => HeapId != 0;
}

public sealed class ProGpuDirectX12RootSignature : IDisposable
{
    private bool _disposed;

    internal ProGpuDirectX12RootSignature(Dx12RootSignatureDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Descriptor = descriptor;
    }

    public Dx12RootSignatureDescriptor Descriptor { get; }

    internal void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ProGpuDirectX12RootSignature));
        }
    }

    public void Dispose()
    {
        _disposed = true;
    }
}

public sealed class ProGpuDirectX12DescriptorHeap : IDisposable
{
    private static long s_nextHeapId;
    private readonly object?[] _entries;
    private bool _disposed;

    internal ProGpuDirectX12DescriptorHeap(Dx12DescriptorHeapDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.NumDescriptors == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(descriptor), "Descriptor heap must contain at least one descriptor.");
        }

        HeapId = Interlocked.Increment(ref s_nextHeapId);
        Descriptor = descriptor;
        _entries = new object?[checked((int)descriptor.NumDescriptors)];
    }

    internal long HeapId { get; }

    public Dx12DescriptorHeapDescriptor Descriptor { get; }

    public uint NumDescriptors => Descriptor.NumDescriptors;

    public Dx12CpuDescriptorHandle GetCpuDescriptorHandle(uint index)
    {
        ThrowIfDisposed();
        ValidateIndex(index);
        return new Dx12CpuDescriptorHandle(HeapId, index);
    }

    public Dx12GpuDescriptorHandle GetGpuDescriptorHandle(uint index)
    {
        ThrowIfDisposed();
        if (!Descriptor.ShaderVisible)
        {
            throw new InvalidOperationException("Cannot query a GPU descriptor handle from a non-shader-visible descriptor heap.");
        }

        ValidateIndex(index);
        return new Dx12GpuDescriptorHandle(HeapId, index);
    }

    public void SetConstantBufferView(uint index, ProGpuDirectXBuffer? buffer)
    {
        SetEntry(index, Dx12DescriptorHeapType.CbvSrvUav, buffer);
    }

    public void SetShaderResourceView(uint index, ProGpuDirectXShaderResourceView? view)
    {
        SetEntry(index, Dx12DescriptorHeapType.CbvSrvUav, view);
    }

    public void SetUnorderedAccessView(uint index, ProGpuDirectXUnorderedAccessView? view)
    {
        SetEntry(index, Dx12DescriptorHeapType.CbvSrvUav, view);
    }

    public void SetSampler(uint index, ProGpuDirectXSamplerState? sampler)
    {
        SetEntry(index, Dx12DescriptorHeapType.Sampler, sampler);
    }

    public void SetRenderTargetView(uint index, ProGpuDirectXRenderTargetView? rtv)
    {
        SetEntry(index, Dx12DescriptorHeapType.Rtv, rtv);
    }

    public void SetDepthStencilView(uint index, ProGpuDirectXDepthStencilView? dsv)
    {
        SetEntry(index, Dx12DescriptorHeapType.Dsv, dsv);
    }

    internal object? GetEntry(uint index)
    {
        ThrowIfDisposed();
        ValidateIndex(index);
        return _entries[index];
    }

    private void SetEntry(uint index, Dx12DescriptorHeapType expectedType, object? value)
    {
        ThrowIfDisposed();
        if (Descriptor.Type != expectedType)
        {
            throw new InvalidOperationException($"Descriptor heap type is {Descriptor.Type}, expected {expectedType}.");
        }

        ValidateIndex(index);
        _entries[index] = value;
    }

    private void ValidateIndex(uint index)
    {
        if (index >= Descriptor.NumDescriptors)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Descriptor index is outside the descriptor heap bounds.");
        }
    }

    internal void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ProGpuDirectX12DescriptorHeap));
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            Array.Clear(_entries);
            _disposed = true;
        }
    }
}

public sealed class ProGpuDirectX12PipelineState : IDisposable
{
    private readonly bool _ownsUnderlying;
    private bool _disposed;

    internal ProGpuDirectX12PipelineState(
        ProGpuDirectXGraphicsPipeline graphicsPipeline,
        ProGpuDirectX12RootSignature? rootSignature,
        bool ownsUnderlying = true)
    {
        GraphicsPipeline = graphicsPipeline ?? throw new ArgumentNullException(nameof(graphicsPipeline));
        RootSignature = rootSignature;
        _ownsUnderlying = ownsUnderlying;
    }

    internal ProGpuDirectX12PipelineState(
        ProGpuDirectXComputePipeline computePipeline,
        ProGpuDirectX12RootSignature? rootSignature,
        bool ownsUnderlying = true)
    {
        ComputePipeline = computePipeline ?? throw new ArgumentNullException(nameof(computePipeline));
        RootSignature = rootSignature;
        _ownsUnderlying = ownsUnderlying;
    }

    public ProGpuDirectXGraphicsPipeline? GraphicsPipeline { get; }

    public ProGpuDirectXComputePipeline? ComputePipeline { get; }

    public ProGpuDirectX12RootSignature? RootSignature { get; }

    public bool IsCompute => ComputePipeline is not null;

    internal void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ProGpuDirectX12PipelineState));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_ownsUnderlying)
        {
            GraphicsPipeline?.Dispose();
            ComputePipeline?.Dispose();
        }

        _disposed = true;
    }
}

public sealed class ProGpuDirectX12Fence : IDisposable
{
    private readonly object _gate = new();
    private readonly List<(ulong TargetValue, TaskCompletionSource Completion)> _waiters = new();
    private ulong _completedValue;
    private bool _disposed;

    internal ProGpuDirectX12Fence(ulong initialValue)
    {
        _completedValue = initialValue;
    }

    public ulong CompletedValue
    {
        get
        {
            lock (_gate)
            {
                return _completedValue;
            }
        }
    }

    public void Signal(ulong value)
    {
        ThrowIfDisposed();
        List<TaskCompletionSource>? toComplete = null;
        lock (_gate)
        {
            if (value > _completedValue)
            {
                _completedValue = value;
            }

            for (var i = _waiters.Count - 1; i >= 0; i--)
            {
                if (_completedValue >= _waiters[i].TargetValue)
                {
                    toComplete ??= new List<TaskCompletionSource>();
                    toComplete.Add(_waiters[i].Completion);
                    _waiters.RemoveAt(i);
                }
            }
        }

        if (toComplete is not null)
        {
            for (var i = 0; i < toComplete.Count; i++)
            {
                toComplete[i].TrySetResult();
            }
        }
    }

    public Task WaitAsync(ulong value, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        lock (_gate)
        {
            if (_completedValue >= value)
            {
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (cancellationToken.CanBeCanceled)
            {
                cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            }

            _waiters.Add((value, tcs));
            return tcs.Task;
        }
    }

    internal void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ProGpuDirectX12Fence));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        List<TaskCompletionSource>? pending = null;
        lock (_gate)
        {
            _disposed = true;
            if (_waiters.Count > 0)
            {
                pending = _waiters.Select(w => w.Completion).ToList();
                _waiters.Clear();
            }
        }

        if (pending is not null)
        {
            for (var i = 0; i < pending.Count; i++)
            {
                pending[i].TrySetCanceled();
            }
        }
    }
}

public sealed class ProGpuDirectX12CommandAllocator : IDisposable
{
    private bool _disposed;

    internal ProGpuDirectX12CommandAllocator(Dx12CommandListType type)
    {
        Type = type;
    }

    public Dx12CommandListType Type { get; }

    public ulong ResetCount { get; private set; }

    public void Reset()
    {
        ThrowIfDisposed();
        ResetCount++;
    }

    internal void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ProGpuDirectX12CommandAllocator));
        }
    }

    public void Dispose()
    {
        _disposed = true;
    }
}

public sealed class ProGpuDirectX12GraphicsCommandList : IDisposable
{
    private readonly List<Action<ProGpuDirectXDeviceContext>> _actions = new();
    private readonly List<Dx12ResourceBarrier> _recordedBarriers = new();
    private readonly Dictionary<long, ProGpuDirectX12DescriptorHeap> _boundHeaps = new();
    private ProGpuDirectX12RootSignature? _graphicsRootSignature;
    private ProGpuDirectX12RootSignature? _computeRootSignature;
    private bool _isClosed;
    private bool _disposed;

    internal ProGpuDirectX12GraphicsCommandList(
        ProGpuDirectX12Device device,
        Dx12CommandListType type,
        ProGpuDirectX12CommandAllocator allocator,
        ProGpuDirectX12PipelineState? initialState)
    {
        Device = device;
        Type = type;
        Allocator = allocator;
        if (initialState is not null)
        {
            SetPipelineState(initialState);
        }
    }

    public ProGpuDirectX12Device Device { get; }

    public Dx12CommandListType Type { get; }

    public ProGpuDirectX12CommandAllocator Allocator { get; private set; }

    public bool IsClosed => _isClosed;

    public int RecordedActionCount => _actions.Count;

    public IReadOnlyList<Dx12ResourceBarrier> RecordedBarriers => _recordedBarriers;

    public void Reset(ProGpuDirectX12CommandAllocator allocator, ProGpuDirectX12PipelineState? initialState = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(allocator);
        allocator.ThrowIfDisposed();
        if (allocator.Type != Type)
        {
            throw new InvalidOperationException($"Command allocator type {allocator.Type} does not match command list type {Type}.");
        }

        Allocator = allocator;
        _actions.Clear();
        _recordedBarriers.Clear();
        _boundHeaps.Clear();
        _graphicsRootSignature = null;
        _computeRootSignature = null;
        _isClosed = false;
        if (initialState is not null)
        {
            SetPipelineState(initialState);
        }
    }

    public void Close()
    {
        ThrowIfDisposed();
        if (_isClosed)
        {
            throw new InvalidOperationException("Command list is already closed.");
        }

        _isClosed = true;
    }

    public void ResourceBarrier(params Dx12ResourceBarrier[] barriers)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(barriers);
        for (var i = 0; i < barriers.Length; i++)
        {
            var barrier = barriers[i] ?? throw new ArgumentNullException(nameof(barriers));
            _recordedBarriers.Add(barrier);
            Device.TrackResourceBarrier(barrier);
        }
    }

    public void SetPipelineState(ProGpuDirectX12PipelineState pipelineState)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(pipelineState);
        pipelineState.ThrowIfDisposed();
        if (pipelineState.GraphicsPipeline is { } graphics)
        {
            _actions.Add(ctx => ctx.SetGraphicsPipeline(graphics));
        }
        else if (pipelineState.ComputePipeline is { } compute)
        {
            _actions.Add(ctx => ctx.SetComputePipeline(compute));
        }
    }

    public void SetGraphicsRootSignature(ProGpuDirectX12RootSignature rootSignature)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(rootSignature);
        rootSignature.ThrowIfDisposed();
        _graphicsRootSignature = rootSignature;
    }

    public void SetComputeRootSignature(ProGpuDirectX12RootSignature rootSignature)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(rootSignature);
        rootSignature.ThrowIfDisposed();
        _computeRootSignature = rootSignature;
    }

    public void SetDescriptorHeaps(params ProGpuDirectX12DescriptorHeap[] descriptorHeaps)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(descriptorHeaps);
        _boundHeaps.Clear();
        for (var i = 0; i < descriptorHeaps.Length; i++)
        {
            var heap = descriptorHeaps[i] ?? throw new ArgumentNullException(nameof(descriptorHeaps));
            heap.ThrowIfDisposed();
            _boundHeaps[heap.HeapId] = heap;
        }
    }

    public void SetGraphicsRootConstantBufferView(uint rootParameterIndex, ProGpuDirectXBuffer? buffer)
    {
        EnsureRecording();
        var param = GetRootParameter(_graphicsRootSignature, rootParameterIndex);
        BindConstantBufferForVisibility(param.ShaderVisibility, param.ShaderRegister, buffer);
    }

    public void SetGraphicsRootShaderResourceView(uint rootParameterIndex, ProGpuDirectXShaderResourceView? view)
    {
        EnsureRecording();
        var param = GetRootParameter(_graphicsRootSignature, rootParameterIndex);
        BindShaderResourceForVisibility(param.ShaderVisibility, param.ShaderRegister, view);
    }

    public void SetGraphicsRootDescriptorTable(uint rootParameterIndex, Dx12GpuDescriptorHandle baseDescriptor)
    {
        EnsureRecording();
        var param = GetRootParameter(_graphicsRootSignature, rootParameterIndex);
        BindDescriptorTable(param, baseDescriptor);
    }

    public void SetComputeRootConstantBufferView(uint rootParameterIndex, ProGpuDirectXBuffer? buffer)
    {
        EnsureRecording();
        var param = GetRootParameter(_computeRootSignature, rootParameterIndex);
        _actions.Add(ctx => ctx.SetConstantBuffer(DxShaderStage.Compute, param.ShaderRegister, buffer));
    }

    public void SetComputeRootShaderResourceView(uint rootParameterIndex, ProGpuDirectXShaderResourceView? view)
    {
        EnsureRecording();
        var param = GetRootParameter(_computeRootSignature, rootParameterIndex);
        _actions.Add(ctx => ctx.SetShaderResource(DxShaderStage.Compute, param.ShaderRegister, view));
    }

    public void SetComputeRootUnorderedAccessView(uint rootParameterIndex, ProGpuDirectXUnorderedAccessView? view)
    {
        EnsureRecording();
        var param = GetRootParameter(_computeRootSignature, rootParameterIndex);
        _actions.Add(ctx => ctx.SetUnorderedAccessView(DxShaderStage.Compute, param.ShaderRegister, view));
    }

    public void SetComputeRootDescriptorTable(uint rootParameterIndex, Dx12GpuDescriptorHandle baseDescriptor)
    {
        EnsureRecording();
        var param = GetRootParameter(_computeRootSignature, rootParameterIndex);
        BindDescriptorTable(param with { ShaderVisibility = DxShaderStageFlags.Compute }, baseDescriptor);
    }

    public void IASetPrimitiveTopology(DxPrimitiveTopology topology)
    {
        EnsureRecording();
        _actions.Add(ctx => ctx.SetPrimitiveTopology(topology));
    }

    public void IASetVertexBuffers(uint startSlot, ProGpuDirectXBuffer buffer, uint strideInBytes, ulong offsetBytes = 0)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(buffer);
        _actions.Add(ctx => ctx.SetVertexBuffer(startSlot, buffer, strideInBytes, offsetBytes));
    }

    public void IASetIndexBuffer(ProGpuDirectXBuffer buffer, DxIndexFormat format = DxIndexFormat.UInt32, ulong offsetBytes = 0)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(buffer);
        var checkedOffset = checked((uint)offsetBytes);
        _actions.Add(ctx => ctx.SetIndexBuffer(buffer, format, checkedOffset));
    }

    public void RSSetViewports(params DxViewport[] viewports)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(viewports);
        if (viewports.Length > 0)
        {
            var vp = viewports[0];
            _actions.Add(ctx => ctx.SetViewport(vp));
        }
    }

    public void RSSetScissorRects(params DxRect[] rects)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(rects);
        if (rects.Length > 0)
        {
            var rect = rects[0];
            _actions.Add(ctx => ctx.SetScissorRect(rect));
        }
    }

    public void OMSetRenderTargets(
        IReadOnlyList<ProGpuDirectXRenderTargetView> renderTargetViews,
        ProGpuDirectXDepthStencilView? depthStencilView = null)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(renderTargetViews);
        var copy = renderTargetViews.ToArray();
        _actions.Add(ctx => ctx.SetRenderTargets(copy, depthStencilView));
    }

    public void OMSetBlendFactor(DxBlendStateDescriptor blendState, DxColor blendFactor, uint sampleMask = 0xFFFFFFFF)
    {
        EnsureRecording();
        _actions.Add(ctx => ctx.SetBlendState(blendState, blendFactor, sampleMask));
    }

    public void ClearRenderTargetView(ProGpuDirectXRenderTargetView renderTargetView, DxColor color)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(renderTargetView);
        _actions.Add(ctx => ctx.ClearRenderTarget(renderTargetView, color));
    }

    public void ClearDepthStencilView(
        ProGpuDirectXDepthStencilView depthStencilView,
        DxDepthStencilClearFlags clearFlags = DxDepthStencilClearFlags.DepthStencil,
        float depth = 1f,
        byte stencil = 0)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(depthStencilView);
        _actions.Add(ctx => ctx.ClearDepthStencil(depthStencilView, clearFlags, depth, stencil));
    }

    public void DrawInstanced(
        uint vertexCountPerInstance,
        uint instanceCount = 1,
        uint startVertexLocation = 0,
        uint startInstanceLocation = 0)
    {
        EnsureRecording();
        _actions.Add(ctx => ctx.DrawInstanced(vertexCountPerInstance, instanceCount, startVertexLocation, startInstanceLocation));
    }

    public void DrawIndexedInstanced(
        uint indexCountPerInstance,
        uint instanceCount = 1,
        uint startIndexLocation = 0,
        int baseVertexLocation = 0,
        uint startInstanceLocation = 0)
    {
        EnsureRecording();
        _actions.Add(ctx => ctx.DrawIndexedInstanced(indexCountPerInstance, instanceCount, startIndexLocation, baseVertexLocation, startInstanceLocation));
    }

    public void DrawInstancedIndirect(ProGpuDirectXBuffer argumentBuffer, uint alignedByteOffsetForArgs = 0)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(argumentBuffer);
        _actions.Add(ctx => ctx.DrawInstancedIndirect(argumentBuffer, alignedByteOffsetForArgs));
    }

    public void DrawIndexedInstancedIndirect(ProGpuDirectXBuffer argumentBuffer, uint alignedByteOffsetForArgs = 0)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(argumentBuffer);
        _actions.Add(ctx => ctx.DrawIndexedInstancedIndirect(argumentBuffer, alignedByteOffsetForArgs));
    }

    public void Dispatch(uint threadGroupCountX, uint threadGroupCountY, uint threadGroupCountZ)
    {
        EnsureRecording();
        _actions.Add(ctx => ctx.Dispatch(threadGroupCountX, threadGroupCountY, threadGroupCountZ));
    }

    public void DispatchIndirect(ProGpuDirectXBuffer argumentBuffer, uint alignedByteOffsetForArgs = 0)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(argumentBuffer);
        _actions.Add(ctx => ctx.DispatchIndirect(argumentBuffer, alignedByteOffsetForArgs));
    }

    public void CopyResource(ProGpuDirectXBuffer destination, ProGpuDirectXBuffer source)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);
        _actions.Add(ctx => ctx.CopyResource(destination, source));
    }

    public void CopyResource(ProGpuDirectXTexture2D destination, ProGpuDirectXTexture2D source)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);
        _actions.Add(ctx => ctx.CopyResource(destination, source));
    }

    public void CopyBufferRegion(
        ProGpuDirectXBuffer destination,
        ulong dstOffsetBytes,
        ProGpuDirectXBuffer source,
        ulong srcOffsetBytes,
        ulong byteCount)
    {
        EnsureRecording();
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);
        _actions.Add(ctx => ctx.CopyBufferRegion(destination, dstOffsetBytes, source, srcOffsetBytes, byteCount));
    }

    internal void Replay(ProGpuDirectXDeviceContext context)
    {
        ThrowIfDisposed();
        if (!_isClosed)
        {
            throw new InvalidOperationException("Direct3D 12 command list must be closed before execution.");
        }

        for (var i = 0; i < _actions.Count; i++)
        {
            _actions[i](context);
        }
    }

    private void BindDescriptorTable(Dx12RootParameter param, Dx12GpuDescriptorHandle handle)
    {
        if (!handle.IsValid || !_boundHeaps.TryGetValue(handle.HeapId, out var heap))
        {
            throw new InvalidOperationException("Descriptor table references a descriptor heap that is not bound on this command list.");
        }

        var count = Math.Max(1u, param.DescriptorCount);
        for (var i = 0u; i < count; i++)
        {
            var entry = heap.GetEntry(handle.Index + i);
            var register = param.ShaderRegister + i;
            switch (entry)
            {
                case ProGpuDirectXBuffer cb:
                    BindConstantBufferForVisibility(param.ShaderVisibility, register, cb);
                    break;
                case ProGpuDirectXShaderResourceView srv:
                    BindShaderResourceForVisibility(param.ShaderVisibility, register, srv);
                    break;
                case ProGpuDirectXUnorderedAccessView uav:
                    BindUavForVisibility(param.ShaderVisibility, register, uav);
                    break;
                case ProGpuDirectXSamplerState sampler:
                    BindSamplerForVisibility(param.ShaderVisibility, register, sampler);
                    break;
            }
        }
    }

    private void BindConstantBufferForVisibility(DxShaderStageFlags visibility, uint register, ProGpuDirectXBuffer? buffer)
    {
        foreach (var stage in EnumerateStages(visibility))
        {
            var s = stage;
            _actions.Add(ctx => ctx.SetConstantBuffer(s, register, buffer));
        }
    }

    private void BindShaderResourceForVisibility(DxShaderStageFlags visibility, uint register, ProGpuDirectXShaderResourceView? view)
    {
        foreach (var stage in EnumerateStages(visibility))
        {
            var s = stage;
            _actions.Add(ctx => ctx.SetShaderResource(s, register, view));
        }
    }

    private void BindUavForVisibility(DxShaderStageFlags visibility, uint register, ProGpuDirectXUnorderedAccessView? view)
    {
        foreach (var stage in EnumerateStages(visibility))
        {
            if (stage is DxShaderStage.Compute or DxShaderStage.Pixel)
            {
                var s = stage;
                _actions.Add(ctx => ctx.SetUnorderedAccessView(s, register, view));
            }
        }
    }

    private void BindSamplerForVisibility(DxShaderStageFlags visibility, uint register, ProGpuDirectXSamplerState? sampler)
    {
        foreach (var stage in EnumerateStages(visibility))
        {
            var s = stage;
            _actions.Add(ctx => ctx.SetSampler(s, register, sampler));
        }
    }

    private static IEnumerable<DxShaderStage> EnumerateStages(DxShaderStageFlags flags)
    {
        if ((flags & DxShaderStageFlags.Vertex) != 0) yield return DxShaderStage.Vertex;
        if ((flags & DxShaderStageFlags.Pixel) != 0) yield return DxShaderStage.Pixel;
        if ((flags & DxShaderStageFlags.Compute) != 0) yield return DxShaderStage.Compute;
    }

    private static Dx12RootParameter GetRootParameter(ProGpuDirectX12RootSignature? signature, uint index)
    {
        if (signature is null)
        {
            throw new InvalidOperationException("A root signature must be bound before binding root arguments.");
        }

        if (index >= signature.Descriptor.Parameters.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Root parameter index is out of range.");
        }

        return signature.Descriptor.Parameters[checked((int)index)];
    }

    private void EnsureRecording()
    {
        ThrowIfDisposed();
        if (_isClosed)
        {
            throw new InvalidOperationException("Cannot record commands onto a closed Direct3D 12 command list. Call Reset first.");
        }
    }

    internal void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ProGpuDirectX12GraphicsCommandList));
        }
    }

    public void Dispose()
    {
        _actions.Clear();
        _recordedBarriers.Clear();
        _boundHeaps.Clear();
        _disposed = true;
    }
}

public sealed class ProGpuDirectX12CommandQueue : IDisposable
{
    private readonly ProGpuDirectXDeviceContext _immediateContext;
    private bool _disposed;

    internal ProGpuDirectX12CommandQueue(ProGpuDirectX12Device device, Dx12CommandListType type)
    {
        Device = device;
        Type = type;
        _immediateContext = device.UnderlyingDevice.CreateImmediateContext();
    }

    public ProGpuDirectX12Device Device { get; }

    public Dx12CommandListType Type { get; }

    public ulong ExecutedSubmissionCount { get; private set; }

    public void ExecuteCommandLists(params ProGpuDirectX12GraphicsCommandList[] commandLists)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(commandLists);
        for (var i = 0; i < commandLists.Length; i++)
        {
            var list = commandLists[i] ?? throw new ArgumentNullException(nameof(commandLists));
            list.Replay(_immediateContext);
        }

        _immediateContext.Flush();
        ExecutedSubmissionCount++;
    }

    public void Signal(ProGpuDirectX12Fence fence, ulong value)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(fence);
        fence.ThrowIfDisposed();
        _immediateContext.Flush();
        fence.Signal(value);
    }

    public void Wait(ProGpuDirectX12Fence fence, ulong value)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(fence);
        fence.ThrowIfDisposed();
        if (fence.CompletedValue < value)
        {
            fence.WaitAsync(value).GetAwaiter().GetResult();
        }
    }

    public Task WaitAsync(ProGpuDirectX12Fence fence, ulong value, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(fence);
        fence.ThrowIfDisposed();
        return fence.WaitAsync(value, cancellationToken);
    }

    internal void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ProGpuDirectX12CommandQueue));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _immediateContext.Dispose();
        _disposed = true;
    }
}

public sealed class ProGpuDirectX12Device : IDisposable
{
    private readonly bool _ownsUnderlyingDevice;
    private readonly Dictionary<object, Dx12ResourceStates> _resourceStates = new(ReferenceEqualityComparer.Instance);
    private bool _disposed;

    private ProGpuDirectX12Device(
        ProGpuDirectXDevice underlyingDevice,
        DxFeatureLevel featureLevel,
        bool ownsUnderlyingDevice)
    {
        UnderlyingDevice = underlyingDevice ?? throw new ArgumentNullException(nameof(underlyingDevice));
        FeatureLevel = featureLevel;
        _ownsUnderlyingDevice = ownsUnderlyingDevice;
    }

    public ProGpuDirectXDevice UnderlyingDevice { get; }

    public DxFeatureLevel FeatureLevel { get; }

    public bool IsGpuBacked => UnderlyingDevice.IsGpuBacked;

    public static ProGpuDirectX12Device CreateMetadataDevice(
        DxFeatureLevel featureLevel = DxFeatureLevel.Direct3D12_2,
        ProGpuDirectXDeviceOptions? options = null)
    {
        var device = ProGpuDirectXDevice.CreateMetadataDevice(options);
        return new ProGpuDirectX12Device(device, featureLevel, ownsUnderlyingDevice: true);
    }

    public static ProGpuDirectX12Device FromContext(
        WgpuContext? context,
        DxFeatureLevel featureLevel = DxFeatureLevel.Direct3D12_2,
        ProGpuDirectXDeviceOptions? options = null)
    {
        var device = ProGpuDirectXDevice.FromContext(context, options);
        return new ProGpuDirectX12Device(device, featureLevel, ownsUnderlyingDevice: true);
    }

    public static ProGpuDirectX12Device FromDevice(
        ProGpuDirectXDevice underlyingDevice,
        DxFeatureLevel featureLevel = DxFeatureLevel.Direct3D12_2)
    {
        return new ProGpuDirectX12Device(underlyingDevice, featureLevel, ownsUnderlyingDevice: false);
    }

    public ProGpuDirectX12CommandQueue CreateCommandQueue(Dx12CommandListType type = Dx12CommandListType.Direct)
    {
        ThrowIfDisposed();
        return new ProGpuDirectX12CommandQueue(this, type);
    }

    public ProGpuDirectX12CommandAllocator CreateCommandAllocator(Dx12CommandListType type = Dx12CommandListType.Direct)
    {
        ThrowIfDisposed();
        return new ProGpuDirectX12CommandAllocator(type);
    }

    public ProGpuDirectX12GraphicsCommandList CreateCommandList(
        Dx12CommandListType type,
        ProGpuDirectX12CommandAllocator allocator,
        ProGpuDirectX12PipelineState? initialState = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(allocator);
        return new ProGpuDirectX12GraphicsCommandList(this, type, allocator, initialState);
    }

    public ProGpuDirectX12RootSignature CreateRootSignature(Dx12RootSignatureDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectX12RootSignature(descriptor);
    }

    public ProGpuDirectX12DescriptorHeap CreateDescriptorHeap(Dx12DescriptorHeapDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectX12DescriptorHeap(descriptor);
    }

    public ProGpuDirectX12PipelineState CreateGraphicsPipelineState(
        DxGraphicsPipelineDescriptor descriptor,
        ProGpuDirectX12RootSignature? rootSignature = null)
    {
        ThrowIfDisposed();
        var pipeline = UnderlyingDevice.CreateGraphicsPipeline(descriptor);
        return new ProGpuDirectX12PipelineState(pipeline, rootSignature, ownsUnderlying: true);
    }

    public ProGpuDirectX12PipelineState CreateComputePipelineState(
        DxComputePipelineDescriptor descriptor,
        ProGpuDirectX12RootSignature? rootSignature = null)
    {
        ThrowIfDisposed();
        var pipeline = UnderlyingDevice.CreateComputePipeline(descriptor);
        return new ProGpuDirectX12PipelineState(pipeline, rootSignature, ownsUnderlying: true);
    }

    public ProGpuDirectX12Fence CreateFence(ulong initialValue = 0)
    {
        ThrowIfDisposed();
        return new ProGpuDirectX12Fence(initialValue);
    }

    public ProGpuDirectXBuffer CreateCommittedBuffer(
        DxBufferDescriptor descriptor,
        Dx12ResourceStates initialState = Dx12ResourceStates.Common)
    {
        ThrowIfDisposed();
        var buffer = UnderlyingDevice.CreateBuffer(descriptor);
        _resourceStates[buffer] = initialState;
        return buffer;
    }

    public ProGpuDirectXTexture2D CreateCommittedTexture2D(
        DxTexture2DDescriptor descriptor,
        Dx12ResourceStates initialState = Dx12ResourceStates.Common)
    {
        ThrowIfDisposed();
        var texture = UnderlyingDevice.CreateTexture2D(descriptor);
        _resourceStates[texture] = initialState;
        return texture;
    }

    public ProGpuDirectXShader CreateShader(DxShaderDescriptor descriptor)
    {
        ThrowIfDisposed();
        return UnderlyingDevice.CreateShader(descriptor);
    }

    public ProGpuDirectXInputLayout CreateInputLayout(DxInputLayoutDescriptor descriptor)
    {
        ThrowIfDisposed();
        return UnderlyingDevice.CreateInputLayout(descriptor);
    }

    public ProGpuDirectXRenderTargetView CreateRenderTargetView(
        ProGpuDirectXTexture2D texture,
        DxRenderTargetViewDescriptor? descriptor = null)
    {
        ThrowIfDisposed();
        return UnderlyingDevice.CreateRenderTargetView(texture, descriptor);
    }

    public ProGpuDirectXDepthStencilView CreateDepthStencilView(
        ProGpuDirectXTexture2D texture,
        DxDepthStencilViewDescriptor? descriptor = null)
    {
        ThrowIfDisposed();
        return UnderlyingDevice.CreateDepthStencilView(texture, descriptor);
    }

    public ProGpuDirectXShaderResourceView CreateShaderResourceView(
        ProGpuDirectXTexture2D texture,
        DxShaderResourceViewDescriptor? descriptor = null)
    {
        ThrowIfDisposed();
        return UnderlyingDevice.CreateShaderResourceView(texture, descriptor);
    }

    public ProGpuDirectXShaderResourceView CreateShaderResourceView(
        ProGpuDirectXBuffer buffer,
        DxShaderResourceViewDescriptor descriptor)
    {
        ThrowIfDisposed();
        return UnderlyingDevice.CreateShaderResourceView(buffer, descriptor);
    }

    public ProGpuDirectXUnorderedAccessView CreateUnorderedAccessView(
        ProGpuDirectXTexture2D texture,
        DxUnorderedAccessViewDescriptor? descriptor = null)
    {
        ThrowIfDisposed();
        return UnderlyingDevice.CreateUnorderedAccessView(texture, descriptor);
    }

    public ProGpuDirectXUnorderedAccessView CreateUnorderedAccessView(
        ProGpuDirectXBuffer buffer,
        DxUnorderedAccessViewDescriptor descriptor)
    {
        ThrowIfDisposed();
        return UnderlyingDevice.CreateUnorderedAccessView(buffer, descriptor);
    }

    public ProGpuDirectXSamplerState CreateSamplerState(DxSamplerDescriptor descriptor)
    {
        ThrowIfDisposed();
        return UnderlyingDevice.CreateSamplerState(descriptor);
    }

    public Dx12ResourceStates GetTrackedResourceState(object resource)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(resource);
        return _resourceStates.TryGetValue(resource, out var state) ? state : Dx12ResourceStates.Common;
    }

    internal void TrackResourceBarrier(Dx12ResourceBarrier barrier)
    {
        if (barrier.Type == Dx12ResourceBarrierType.Transition && barrier.Resource is not null)
        {
            _resourceStates[barrier.Resource] = barrier.StateAfter;
        }
    }

    internal void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ProGpuDirectX12Device));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _resourceStates.Clear();
        if (_ownsUnderlyingDevice)
        {
            UnderlyingDevice.Dispose();
        }

        _disposed = true;
    }
}

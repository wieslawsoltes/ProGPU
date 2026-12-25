namespace ProGPU.DirectX;

internal static class ProGpuDirectXNativeBindingMap
{
    private const uint StageStride = 512;
    private const uint ConstantBufferBase = 0;
    private const uint ShaderResourceBase = 64;
    private const uint SamplerBase = 256;
    private const uint UnorderedAccessBase = 320;

    internal const uint CompactStageStride = 240;
    internal const uint CompactConstantBufferBase = 0;
    internal const uint CompactConstantBufferLimit = 32;
    internal const uint CompactShaderResourceBase = 32;
    internal const uint CompactShaderResourceLimit = 96;
    internal const uint CompactSamplerBase = 128;
    internal const uint CompactSamplerLimit = 32;
    internal const uint CompactUnorderedAccessBase = 160;
    internal const uint CompactUnorderedAccessLimit = 80;
    internal const uint MaxWebGpuBindingsPerBindGroup = 1000;

    public static uint GetNativeBinding(DxShaderStage stage, ProGpuDirectXBindingKind kind, uint slot)
    {
        return GetNativeBinding(stage, kind, slot, DxBindingLayoutMode.Flat512);
    }

    public static uint GetNativeBinding(
        DxShaderStage stage,
        ProGpuDirectXBindingKind kind,
        uint slot,
        DxBindingLayoutMode layoutMode)
    {
        if (layoutMode == DxBindingLayoutMode.CompactWebGpu)
        {
            return GetCompactWebGpuBinding(stage, kind, slot);
        }

        return GetStageBase(stage) + GetKindBase(kind) + slot;
    }

    public static uint GetCompactWebGpuBinding(DxShaderStage stage, ProGpuDirectXBindingKind kind, uint slot)
    {
        var limit = GetCompactKindLimit(kind);
        if (slot >= limit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(slot),
                slot,
                $"DirectX compact WebGPU binding slot for {kind} must be less than {limit}.");
        }

        var binding = GetCompactStageBase(stage) + GetCompactKindBase(kind) + slot;
        if (binding >= MaxWebGpuBindingsPerBindGroup)
        {
            throw new ArgumentOutOfRangeException(
                nameof(slot),
                slot,
                $"Computed WebGPU binding index {binding} exceeds the portable limit of {MaxWebGpuBindingsPerBindGroup}.");
        }

        return binding;
    }

    public static uint GetConstantBufferBinding(DxShaderStage stage, uint slot)
    {
        return GetNativeBinding(stage, ProGpuDirectXBindingKind.ConstantBuffer, slot, DxBindingLayoutMode.Flat512);
    }

    public static uint GetConstantBufferBindingForLayout(DxShaderStage stage, uint slot, DxBindingLayoutMode layoutMode)
    {
        return GetNativeBinding(stage, ProGpuDirectXBindingKind.ConstantBuffer, slot, layoutMode);
    }

    public static uint GetShaderResourceBinding(DxShaderStage stage, uint slot)
    {
        return GetNativeBinding(stage, ProGpuDirectXBindingKind.ShaderResourceView, slot, DxBindingLayoutMode.Flat512);
    }

    public static uint GetShaderResourceBindingForLayout(DxShaderStage stage, uint slot, DxBindingLayoutMode layoutMode)
    {
        return GetNativeBinding(stage, ProGpuDirectXBindingKind.ShaderResourceView, slot, layoutMode);
    }

    public static uint GetSamplerBinding(DxShaderStage stage, uint slot)
    {
        return GetNativeBinding(stage, ProGpuDirectXBindingKind.Sampler, slot, DxBindingLayoutMode.Flat512);
    }

    public static uint GetSamplerBindingForLayout(DxShaderStage stage, uint slot, DxBindingLayoutMode layoutMode)
    {
        return GetNativeBinding(stage, ProGpuDirectXBindingKind.Sampler, slot, layoutMode);
    }

    private static uint GetStageBase(DxShaderStage stage)
    {
        return stage switch
        {
            DxShaderStage.Vertex => 0,
            DxShaderStage.Pixel => StageStride,
            DxShaderStage.Geometry => StageStride * 2,
            DxShaderStage.Compute => StageStride * 3,
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, null)
        };
    }

    private static uint GetCompactStageBase(DxShaderStage stage)
    {
        return stage switch
        {
            DxShaderStage.Vertex => 0,
            DxShaderStage.Pixel => CompactStageStride,
            DxShaderStage.Geometry => CompactStageStride * 2,
            DxShaderStage.Compute => CompactStageStride * 3,
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, null)
        };
    }

    private static uint GetKindBase(ProGpuDirectXBindingKind kind)
    {
        return kind switch
        {
            ProGpuDirectXBindingKind.ConstantBuffer => ConstantBufferBase,
            ProGpuDirectXBindingKind.ShaderResourceView => ShaderResourceBase,
            ProGpuDirectXBindingKind.Sampler => SamplerBase,
            ProGpuDirectXBindingKind.UnorderedAccessView => UnorderedAccessBase,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
    }

    private static uint GetCompactKindBase(ProGpuDirectXBindingKind kind)
    {
        return kind switch
        {
            ProGpuDirectXBindingKind.ConstantBuffer => CompactConstantBufferBase,
            ProGpuDirectXBindingKind.ShaderResourceView => CompactShaderResourceBase,
            ProGpuDirectXBindingKind.Sampler => CompactSamplerBase,
            ProGpuDirectXBindingKind.UnorderedAccessView => CompactUnorderedAccessBase,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
    }

    private static uint GetCompactKindLimit(ProGpuDirectXBindingKind kind)
    {
        return kind switch
        {
            ProGpuDirectXBindingKind.ConstantBuffer => CompactConstantBufferLimit,
            ProGpuDirectXBindingKind.ShaderResourceView => CompactShaderResourceLimit,
            ProGpuDirectXBindingKind.Sampler => CompactSamplerLimit,
            ProGpuDirectXBindingKind.UnorderedAccessView => CompactUnorderedAccessLimit,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
    }
}

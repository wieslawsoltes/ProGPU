namespace ProGPU.DirectX;

public sealed class ProGpuDirectXCapabilities
{
    private static readonly DxFeatureLevel[] s_featureLevels =
    [
        DxFeatureLevel.Direct3D11_1,
        DxFeatureLevel.Direct3D11_0,
        DxFeatureLevel.Direct3D10_1,
        DxFeatureLevel.Direct3D10_0,
        DxFeatureLevel.Direct3D9_3
    ];

    internal ProGpuDirectXCapabilities(
        bool isGpuBacked,
        uint maxTextureDimension2D,
        bool supportsReadWriteStorageTextures,
        bool supportsRwByteAddressBufferInterlockedCompareExchange,
        bool supportsFragmentFrontFacingBuiltin,
        uint maxBindingsPerBindGroup = 2048,
        DxBindingLayoutMode preferredBindingLayoutMode = DxBindingLayoutMode.Flat512,
        bool supportsNativeSwapChainPresentation = false)
    {
        IsGpuBacked = isGpuBacked;
        MaxTextureDimension2D = maxTextureDimension2D;
        SupportsReadWriteStorageTextures = supportsReadWriteStorageTextures;
        SupportsRwByteAddressBufferInterlockedCompareExchange = supportsRwByteAddressBufferInterlockedCompareExchange;
        SupportsFragmentFrontFacingBuiltin = supportsFragmentFrontFacingBuiltin;
        MaxBindingsPerBindGroup = maxBindingsPerBindGroup;
        PreferredBindingLayoutMode = preferredBindingLayoutMode;
        SupportsNativeSwapChainPresentation = supportsNativeSwapChainPresentation;
    }

    public bool IsGpuBacked { get; }

    public IReadOnlyList<DxFeatureLevel> SupportedFeatureLevels => s_featureLevels;

    public DxFeatureLevel HighestFeatureLevel => s_featureLevels[0];

    public uint MaxTextureDimension2D { get; }

    public uint MaxBindingsPerBindGroup { get; }

    public DxBindingLayoutMode PreferredBindingLayoutMode { get; }

    public uint MaxRenderTargets => 8;

    public bool SupportsMultiRenderTargets => true;

    public bool SupportsIndirectDrawAndDispatch => true;

    public bool SupportsAsyncReadback => true;

    public bool SupportsNativeSwapChainPresentation { get; }

    public bool SupportsReadWriteStorageTextures { get; }

    public bool SupportsRwByteAddressBufferInterlockedCompareExchange { get; }

    public bool SupportsFragmentFrontFacingBuiltin { get; }

    public bool SupportsDirect3D12 => true;

    public bool SupportsFeatureLevel(DxFeatureLevel featureLevel)
    {
        return s_featureLevels.Contains(featureLevel) ||
            featureLevel is DxFeatureLevel.Direct3D12_0 or DxFeatureLevel.Direct3D12_1 or DxFeatureLevel.Direct3D12_2;
    }

    public bool SupportsFormat(DxResourceFormat format)
    {
        return format is not DxResourceFormat.Unknown;
    }
}

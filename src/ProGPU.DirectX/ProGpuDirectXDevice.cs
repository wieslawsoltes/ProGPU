using ProGPU.Backend;
using System.Runtime.InteropServices;

namespace ProGPU.DirectX;

public sealed class ProGpuDirectXDevice : IDisposable
{
    private bool _isDisposed;

    private ProGpuDirectXDevice(WgpuContext? context, ProGpuDirectXDeviceOptions options)
    {
        Context = context;
        Options = options;
        var isGpuBacked = context is { IsDisposed: false, Device: not null, Queue: not null };
        uint maxTextureDimension2D = 16384;
        if (isGpuBacked && context!.TryGetCacheRasterLimits(out var queriedWidth, out var queriedHeight))
        {
            var queriedMax = Math.Min(queriedWidth, queriedHeight);
            if (queriedMax > 0)
            {
                maxTextureDimension2D = queriedMax;
            }
        }

        var isBrowserOrDawn = context is { BackendKind: WgpuBackendKind.BrowserWebGpu or WgpuBackendKind.DawnNative };
        var maxBindingsPerBindGroup = isBrowserOrDawn
            ? ProGpuDirectXNativeBindingMap.MaxWebGpuBindingsPerBindGroup
            : 2048u;
        var preferredBindingLayoutMode = options.BindingLayoutMode ??
            (maxBindingsPerBindGroup < 2048u ? DxBindingLayoutMode.CompactWebGpu : DxBindingLayoutMode.Flat512);

        // wgpu-native's Naga HLSL (Windows) and MSL (macOS) backends return
        // Unimplemented("atomic CompareExchange"); Linux Vulkan, Dawn, and Browser support it.
        var supportsCompareExchange = isGpuBacked &&
            (isBrowserOrDawn || RuntimeInformation.IsOSPlatform(OSPlatform.Linux));

        Capabilities = new ProGpuDirectXCapabilities(
            isGpuBacked: isGpuBacked,
            maxTextureDimension2D: maxTextureDimension2D,
            supportsReadWriteStorageTextures: context?.SupportsReadOnlyAndReadWriteStorageTextures == true,
            supportsRwByteAddressBufferInterlockedCompareExchange: supportsCompareExchange,
            supportsFragmentFrontFacingBuiltin: options.PreferNativeFrontFacingBuiltin,
            maxBindingsPerBindGroup: maxBindingsPerBindGroup,
            preferredBindingLayoutMode: preferredBindingLayoutMode,
            supportsNativeSwapChainPresentation: isGpuBacked);

        if (options.RequireGpuBackedResources && !Capabilities.IsGpuBacked)
        {
            throw new InvalidOperationException("A GPU-backed WgpuContext is required for this DirectX device.");
        }

        if (!Capabilities.SupportsFeatureLevel(options.MinimumFeatureLevel))
        {
            throw new NotSupportedException($"DirectX feature level {options.MinimumFeatureLevel} is not supported by the ProGPU shim.");
        }
    }

    public WgpuContext? Context { get; }

    public ProGpuDirectXDeviceOptions Options { get; }

    public ProGpuDirectXCapabilities Capabilities { get; }

    public bool IsGpuBacked => Capabilities.IsGpuBacked;

    public static ProGpuDirectXDevice CreateMetadataDevice(ProGpuDirectXDeviceOptions? options = null)
    {
        return new ProGpuDirectXDevice(null, options ?? new ProGpuDirectXDeviceOptions());
    }

    public static ProGpuDirectXDevice FromCurrentContext(ProGpuDirectXDeviceOptions? options = null)
    {
        return FromContext(WgpuContext.Current, options);
    }

    public static ProGpuDirectXDevice FromContext(WgpuContext? context, ProGpuDirectXDeviceOptions? options = null)
    {
        return new ProGpuDirectXDevice(context, options ?? new ProGpuDirectXDeviceOptions());
    }

    public ProGpuDirectXDeviceContext CreateImmediateContext()
    {
        ThrowIfDisposed();
        return new ProGpuDirectXDeviceContext(this, isDeferred: false);
    }

    public ProGpuDirectXDeviceContext CreateDeferredContext()
    {
        ThrowIfDisposed();
        return new ProGpuDirectXDeviceContext(this, isDeferred: true);
    }

    public ProGpuDirectXBuffer CreateBuffer(DxBufferDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectXBuffer(this, descriptor);
    }

    public ProGpuDirectXTexture1D CreateTexture1D(DxTexture1DDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectXTexture1D(this, descriptor);
    }

    public ProGpuDirectXTexture2D CreateTexture2D(DxTexture2DDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectXTexture2D(this, descriptor);
    }

    public ProGpuDirectXTexture2D CreateTextureCube(DxTexture2DDescriptor descriptor)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.Width != descriptor.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(descriptor), "Cube textures require equal width and height.");
        }

        var arraySize = descriptor.ArraySize < 6 ? 6u : descriptor.ArraySize;
        if (arraySize % 6 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(descriptor), "Cube texture array size must be a multiple of 6.");
        }

        return new ProGpuDirectXTexture2D(this, descriptor with { ArraySize = arraySize });
    }

    public ProGpuDirectXTexture3D CreateTexture3D(DxTexture3DDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectXTexture3D(this, descriptor);
    }

    public ProGpuDirectXSwapChain CreateSwapChain(DxSwapChainDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectXSwapChain(this, descriptor);
    }

    public ProGpuDirectXShader CreateShader(DxShaderDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectXShader(this, descriptor);
    }

    public ProGpuDirectXInputLayout CreateInputLayout(DxInputLayoutDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectXInputLayout(descriptor);
    }

    public ProGpuDirectXGraphicsPipeline CreateGraphicsPipeline(DxGraphicsPipelineDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectXGraphicsPipeline(this, descriptor);
    }

    public ProGpuDirectXComputePipeline CreateComputePipeline(DxComputePipelineDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectXComputePipeline(this, descriptor);
    }

    public ProGpuDirectXShaderResourceView CreateShaderResourceView(
        ProGpuDirectXTexture1D texture,
        DxShaderResourceViewDescriptor? descriptor = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        return new ProGpuDirectXShaderResourceView(this, texture, descriptor ?? CreateDefaultShaderResourceViewDescriptor(texture));
    }

    public ProGpuDirectXShaderResourceView CreateShaderResourceView(
        ProGpuDirectXTexture2D texture,
        DxShaderResourceViewDescriptor? descriptor = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        return new ProGpuDirectXShaderResourceView(this, texture, descriptor ?? CreateDefaultShaderResourceViewDescriptor(texture));
    }

    public ProGpuDirectXShaderResourceView CreateShaderResourceView(
        ProGpuDirectXTexture3D texture,
        DxShaderResourceViewDescriptor? descriptor = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        return new ProGpuDirectXShaderResourceView(
            this,
            texture,
            descriptor ?? CreateDefaultShaderResourceViewDescriptor(texture));
    }

    public ProGpuDirectXShaderResourceView CreateShaderResourceView(
        ProGpuDirectXBuffer buffer,
        DxShaderResourceViewDescriptor descriptor)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(descriptor);
        return new ProGpuDirectXShaderResourceView(this, buffer, descriptor);
    }

    private static DxShaderResourceViewDescriptor CreateDefaultShaderResourceViewDescriptor(ProGpuDirectXTexture1D texture)
    {
        return new DxShaderResourceViewDescriptor
        {
            Dimension = DxResourceViewDimension.Texture1D,
            MipLevels = texture.Descriptor.MipLevels,
            ArraySize = texture.Descriptor.ArraySize
        };
    }

    private static DxShaderResourceViewDescriptor CreateDefaultShaderResourceViewDescriptor(ProGpuDirectXTexture2D texture)
    {
        return new DxShaderResourceViewDescriptor
        {
            Dimension = texture.Descriptor.ArraySize > 1
                ? DxResourceViewDimension.Texture2DArray
                : DxResourceViewDimension.Texture2D,
            MipLevels = texture.Descriptor.MipLevels,
            ArraySize = texture.Descriptor.ArraySize
        };
    }

    private static DxShaderResourceViewDescriptor CreateDefaultShaderResourceViewDescriptor(ProGpuDirectXTexture3D texture)
    {
        return new DxShaderResourceViewDescriptor
        {
            Dimension = DxResourceViewDimension.Texture3D,
            MipLevels = texture.Descriptor.MipLevels
        };
    }

    public ProGpuDirectXUnorderedAccessView CreateUnorderedAccessView(
        ProGpuDirectXTexture2D texture,
        DxUnorderedAccessViewDescriptor? descriptor = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        return new ProGpuDirectXUnorderedAccessView(this, texture, descriptor ?? new DxUnorderedAccessViewDescriptor());
    }

    public ProGpuDirectXUnorderedAccessView CreateUnorderedAccessView(
        ProGpuDirectXBuffer buffer,
        DxUnorderedAccessViewDescriptor descriptor)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(descriptor);
        return new ProGpuDirectXUnorderedAccessView(this, buffer, descriptor);
    }

    public ProGpuDirectXRenderTargetView CreateRenderTargetView(
        ProGpuDirectXTexture2D texture,
        DxRenderTargetViewDescriptor? descriptor = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        return new ProGpuDirectXRenderTargetView(this, texture, descriptor ?? new DxRenderTargetViewDescriptor());
    }

    public ProGpuDirectXDepthStencilView CreateDepthStencilView(
        ProGpuDirectXTexture2D texture,
        DxDepthStencilViewDescriptor? descriptor = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(texture);
        return new ProGpuDirectXDepthStencilView(this, texture, descriptor ?? new DxDepthStencilViewDescriptor());
    }

    public ProGpuDirectXSamplerState CreateSamplerState(DxSamplerDescriptor descriptor)
    {
        ThrowIfDisposed();
        return new ProGpuDirectXSamplerState(this, descriptor);
    }

    internal void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(ProGpuDirectXDevice));
        }
    }

    public void Dispose()
    {
        _isDisposed = true;
    }
}

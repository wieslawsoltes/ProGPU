namespace ProGPU.DirectX;

public readonly record struct DxColor(float R, float G, float B, float A)
{
    public static DxColor Transparent { get; } = new(0f, 0f, 0f, 0f);
    public static DxColor Black { get; } = new(0f, 0f, 0f, 1f);
}

public readonly record struct DxViewport(
    float X,
    float Y,
    float Width,
    float Height,
    float MinDepth = 0f,
    float MaxDepth = 1f);

public readonly record struct DxRect(int X, int Y, int Width, int Height);

public sealed record ProGpuDirectXDeviceOptions
{
    public DxFeatureLevel MinimumFeatureLevel { get; init; } = DxFeatureLevel.Direct3D9_3;
    public bool RequireGpuBackedResources { get; init; }
    public bool EnableValidation { get; init; }
    public DxBindingLayoutMode? BindingLayoutMode { get; init; }
    public bool PreferNativeFrontFacingBuiltin { get; init; }
    public string Label { get; init; } = "ProGPU DirectX Device";
}

public sealed record DxBufferDescriptor
{
    public required uint SizeInBytes { get; init; }
    public DxBufferUsage Usage { get; init; } = DxBufferUsage.Vertex | DxBufferUsage.CopyDestination;
    public DxCpuAccessFlags CpuAccess { get; init; } = DxCpuAccessFlags.None;
    public uint StrideInBytes { get; init; }
    public string Label { get; init; } = "DirectXBuffer";
}

public sealed record DxVertexBufferBinding(
    ProGpuDirectXBuffer Buffer,
    uint StrideInBytes,
    ulong OffsetBytes);

public sealed record DxTexture1DDescriptor
{
    public required uint Width { get; init; }
    public DxResourceFormat Format { get; init; } = DxResourceFormat.R8G8B8A8Unorm;
    public DxTextureUsage Usage { get; init; } = DxTextureUsage.ShaderResource | DxTextureUsage.CopyDestination;
    public DxCpuAccessFlags CpuAccess { get; init; } = DxCpuAccessFlags.None;
    public uint MipLevels { get; init; } = 1;
    public uint ArraySize { get; init; } = 1;
    public string Label { get; init; } = "DirectXTexture1D";
}

public sealed record DxTexture2DDescriptor
{
    public required uint Width { get; init; }
    public required uint Height { get; init; }
    public DxResourceFormat Format { get; init; } = DxResourceFormat.B8G8R8A8Unorm;
    public DxTextureUsage Usage { get; init; } = DxTextureUsage.ShaderResource | DxTextureUsage.RenderTarget | DxTextureUsage.CopyDestination;
    public DxCpuAccessFlags CpuAccess { get; init; } = DxCpuAccessFlags.None;
    public uint MipLevels { get; init; } = 1;
    public uint ArraySize { get; init; } = 1;
    public uint SampleCount { get; init; } = 1;
    public string Label { get; init; } = "DirectXTexture2D";
}

public sealed record DxTexture3DDescriptor
{
    public required uint Width { get; init; }
    public required uint Height { get; init; }
    public required uint Depth { get; init; }
    public DxResourceFormat Format { get; init; } = DxResourceFormat.B8G8R8A8Unorm;
    public DxTextureUsage Usage { get; init; } = DxTextureUsage.ShaderResource | DxTextureUsage.CopyDestination;
    public DxCpuAccessFlags CpuAccess { get; init; } = DxCpuAccessFlags.None;
    public uint MipLevels { get; init; } = 1;
    public string Label { get; init; } = "DirectXTexture3D";
}

public sealed record DxSwapChainDescriptor
{
    public required uint Width { get; init; }
    public required uint Height { get; init; }
    public DxResourceFormat Format { get; init; } = DxResourceFormat.B8G8R8A8Unorm;
    public DxPresentMode PresentMode { get; init; } = DxPresentMode.Immediate;
    public uint BufferCount { get; init; } = 2;
    public bool AllowTearing { get; init; }
    public DxSwapChainColorSpace ColorSpace { get; init; } = DxSwapChainColorSpace.Srgb;
    public IntPtr SurfaceHandle { get; init; }
    public string Label { get; init; } = "DirectXSwapChain";
}

public readonly record struct DxBox(
    uint Left,
    uint Top,
    uint Front,
    uint Right,
    uint Bottom,
    uint Back)
{
    public uint Width => Right > Left ? Right - Left : 0;
    public uint Height => Bottom > Top ? Bottom - Top : 0;
    public uint Depth => Back > Front ? Back - Front : 0;
}

public sealed record DxDrawCall(
    DxPrimitiveTopology Topology,
    uint VertexCount,
    uint StartVertexLocation,
    uint InstanceCount,
    uint StartInstanceLocation);

public sealed record DxDrawIndexedCall(
    DxPrimitiveTopology Topology,
    uint IndexCount,
    uint StartIndexLocation,
    int BaseVertexLocation,
    uint InstanceCount,
    uint StartInstanceLocation,
    DxIndexFormat IndexFormat);

public sealed record DxDrawIndirectCall(
    DxPrimitiveTopology Topology,
    bool IsIndexed,
    ulong AlignedByteOffsetForArgs,
    DxIndexFormat IndexFormat = DxIndexFormat.UInt32);

public sealed record DxDispatchIndirectCall(ulong AlignedByteOffsetForArgs);

public sealed record DxCopyBufferRegionCall(
    ulong DestinationOffsetBytes,
    ulong SourceOffsetBytes,
    ulong SizeInBytes);

public sealed record DxCopySubresourceRegionCall(
    uint DestinationSubresource,
    uint DestinationX,
    uint DestinationY,
    uint DestinationZ,
    uint SourceSubresource,
    DxBox? SourceBox);

public sealed record DxShaderDescriptor
{
    public required DxShaderStage Stage { get; init; }
    public DxShaderSourceKind SourceKind { get; init; } = DxShaderSourceKind.Wgsl;
    public string? Source { get; init; }
    public ReadOnlyMemory<byte> Bytecode { get; init; } = ReadOnlyMemory<byte>.Empty;
    public string? EntryPoint { get; init; }
    public DxBindingLayoutMode? BindingLayoutMode { get; init; }
    public string Label { get; init; } = "DirectXShader";
}

public sealed record DxInputElementDescriptor
{
    public required string SemanticName { get; init; }
    public uint SemanticIndex { get; init; }
    public DxResourceFormat Format { get; init; } = DxResourceFormat.R32G32B32A32Float;
    public uint InputSlot { get; init; }
    public uint AlignedByteOffset { get; init; }
    public DxInputClassification InputSlotClass { get; init; } = DxInputClassification.PerVertexData;
    public uint InstanceDataStepRate { get; init; }
    public uint? ShaderLocation { get; init; }
}

public sealed record DxInputLayoutDescriptor
{
    public IReadOnlyList<DxInputElementDescriptor> Elements { get; init; } = Array.Empty<DxInputElementDescriptor>();
    public string Label { get; init; } = "DirectXInputLayout";
}

public sealed record DxRasterizerStateDescriptor
{
    public DxFillMode FillMode { get; init; } = DxFillMode.Solid;
    public DxCullMode CullMode { get; init; } = DxCullMode.Back;
    public DxFrontFace FrontFace { get; init; } = DxFrontFace.Clockwise;
    public bool ScissorEnable { get; init; }
    public int DepthBias { get; init; }
    public float DepthBiasClamp { get; init; }
    public float SlopeScaledDepthBias { get; init; }
}

public sealed record DxBlendStateDescriptor
{
    public bool EnableBlend { get; init; }
    public DxBlendFactor SourceColor { get; init; } = DxBlendFactor.SourceAlpha;
    public DxBlendFactor DestinationColor { get; init; } = DxBlendFactor.InverseSourceAlpha;
    public DxBlendOperation ColorOperation { get; init; } = DxBlendOperation.Add;
    public DxBlendFactor SourceAlpha { get; init; } = DxBlendFactor.One;
    public DxBlendFactor DestinationAlpha { get; init; } = DxBlendFactor.InverseSourceAlpha;
    public DxBlendOperation AlphaOperation { get; init; } = DxBlendOperation.Add;
    public DxColorWriteMask WriteMask { get; init; } = DxColorWriteMask.All;
    public bool AlphaToCoverageEnable { get; init; }
    public bool IndependentBlendEnable { get; init; }
    public IReadOnlyList<DxBlendStateDescriptor>? RenderTargetBlendStates { get; init; }
}

public sealed record DxDepthStencilStateDescriptor
{
    public bool DepthEnable { get; init; } = true;
    public DxDepthWriteMask DepthWriteMask { get; init; } = DxDepthWriteMask.All;
    public DxComparisonFunction DepthFunction { get; init; } = DxComparisonFunction.Less;
    public bool StencilEnable { get; init; }
    public byte StencilReadMask { get; init; } = 0xFF;
    public byte StencilWriteMask { get; init; } = 0xFF;
    public byte StencilReference { get; init; }
    public DxStencilFaceDescriptor FrontFace { get; init; } = new();
    public DxStencilFaceDescriptor BackFace { get; init; } = new();
}

public sealed record DxStencilFaceDescriptor
{
    public DxStencilOperation FailOperation { get; init; } = DxStencilOperation.Keep;
    public DxStencilOperation DepthFailOperation { get; init; } = DxStencilOperation.Keep;
    public DxStencilOperation PassOperation { get; init; } = DxStencilOperation.Keep;
    public DxComparisonFunction Function { get; init; } = DxComparisonFunction.Always;
}

public sealed record DxGraphicsPipelineDescriptor
{
    public required ProGpuDirectXShader VertexShader { get; init; }
    public ProGpuDirectXShader? PixelShader { get; init; }
    public ProGpuDirectXInputLayout? InputLayout { get; init; }
    public DxPrimitiveTopology Topology { get; init; } = DxPrimitiveTopology.TriangleList;
    public DxIndexFormat? StripIndexFormat { get; init; }
    public DxResourceFormat RenderTargetFormat { get; init; } = DxResourceFormat.B8G8R8A8Unorm;
    public IReadOnlyList<DxResourceFormat>? RenderTargetFormats { get; init; }
    public DxResourceFormat DepthStencilFormat { get; init; } = DxResourceFormat.Unknown;
    public uint SampleCount { get; init; } = 1;
    public uint SampleMask { get; init; } = 0xFFFFFFFF;
    public DxRasterizerStateDescriptor RasterizerState { get; init; } = new();
    public DxBlendStateDescriptor BlendState { get; init; } = new();
    public DxDepthStencilStateDescriptor DepthStencilState { get; init; } = new();
    public string Label { get; init; } = "DirectXGraphicsPipeline";
}

public sealed record DxComputePipelineDescriptor
{
    public required ProGpuDirectXShader ComputeShader { get; init; }
    public string Label { get; init; } = "DirectXComputePipeline";
}

public sealed record DxDispatchCall(uint ThreadGroupCountX, uint ThreadGroupCountY, uint ThreadGroupCountZ);

public sealed record DxShaderResourceViewDescriptor
{
    public DxResourceViewDimension Dimension { get; init; } = DxResourceViewDimension.Texture2D;
    public DxResourceFormat Format { get; init; } = DxResourceFormat.Unknown;
    public uint MostDetailedMip { get; init; }
    public uint MipLevels { get; init; } = 1;
    public uint FirstArraySlice { get; init; }
    public uint ArraySize { get; init; } = 1;
    public uint FirstElement { get; init; }
    public uint ElementCount { get; init; }
    public uint ElementStrideInBytes { get; init; }
    public string Label { get; init; } = "DirectXShaderResourceView";
}

public sealed record DxUnorderedAccessViewDescriptor
{
    public DxResourceViewDimension Dimension { get; init; } = DxResourceViewDimension.Texture2D;
    public DxResourceFormat Format { get; init; } = DxResourceFormat.Unknown;
    public DxUnorderedAccessViewAccess Access { get; init; } = DxUnorderedAccessViewAccess.WriteOnly;
    public uint MipSlice { get; init; }
    public uint FirstArraySlice { get; init; }
    public uint ArraySize { get; init; } = 1;
    public uint FirstElement { get; init; }
    public uint ElementCount { get; init; }
    public uint ElementStrideInBytes { get; init; }
    public string Label { get; init; } = "DirectXUnorderedAccessView";
}

public sealed record DxRenderTargetViewDescriptor
{
    public DxResourceViewDimension Dimension { get; init; } = DxResourceViewDimension.Texture2D;
    public DxResourceFormat Format { get; init; } = DxResourceFormat.Unknown;
    public uint MipSlice { get; init; }
    public uint FirstArraySlice { get; init; }
    public uint ArraySize { get; init; } = 1;
    public string Label { get; init; } = "DirectXRenderTargetView";
}

public sealed record DxDepthStencilViewDescriptor
{
    public DxResourceViewDimension Dimension { get; init; } = DxResourceViewDimension.Texture2D;
    public DxResourceFormat Format { get; init; } = DxResourceFormat.Unknown;
    public uint MipSlice { get; init; }
    public uint FirstArraySlice { get; init; }
    public uint ArraySize { get; init; } = 1;
    public string Label { get; init; } = "DirectXDepthStencilView";
}

public sealed record DxSamplerDescriptor
{
    public DxFilter Filter { get; init; } = DxFilter.MinMagMipLinear;
    public DxTextureAddressMode AddressU { get; init; } = DxTextureAddressMode.Clamp;
    public DxTextureAddressMode AddressV { get; init; } = DxTextureAddressMode.Clamp;
    public DxTextureAddressMode AddressW { get; init; } = DxTextureAddressMode.Clamp;
    public DxComparisonFunction? ComparisonFunction { get; init; }
    public float MinimumLod { get; init; }
    public float MaximumLod { get; init; } = 32f;
    public ushort MaximumAnisotropy { get; init; } = 1;
    public bool NonFiltering { get; init; }
    public string Label { get; init; } = "DirectXSamplerState";
}

public sealed record DxConstantBufferBinding(DxShaderStage Stage, uint Slot);

public sealed record DxShaderResourceBinding(DxShaderStage Stage, uint Slot);

public sealed record DxCopyResourceCall(string Kind);

public sealed record DxResolveSubresourceCall(
    uint DestinationSubresource,
    uint SourceSubresource,
    DxResourceFormat Format);

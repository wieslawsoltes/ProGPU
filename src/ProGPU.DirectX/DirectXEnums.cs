namespace ProGPU.DirectX;

public enum DxFeatureLevel
{
    Direct3D9_3,
    Direct3D10_0,
    Direct3D10_1,
    Direct3D11_0,
    Direct3D11_1,
    Direct3D12_0,
    Direct3D12_1,
    Direct3D12_2
}

public enum DxResourceFormat
{
    Unknown,
    R8Unorm,
    R8G8B8A8Unorm,
    R8G8B8A8UnormSrgb,
    B8G8R8A8Unorm,
    B8G8R8A8UnormSrgb,
    R16Float,
    R32Float,
    R32UInt,
    R32SInt,
    R32G32Float,
    R32G32UInt,
    R32G32SInt,
    R32G32B32Float,
    R32G32B32UInt,
    R32G32B32SInt,
    R32G32B32A32Float,
    R32G32B32A32UInt,
    R32G32B32A32SInt,
    D24UnormS8UInt,
    D32Float,
    R8G8Unorm,
    R16Unorm,
    R16UInt,
    R16SInt,
    R16G16Float,
    R16G16B16A16Float,
    R16G16B16A16Unorm,
    R10G10B10A2Unorm,
    R11G11B10Float,
    D16Unorm,
    D32FloatS8X24UInt,
    BC1Unorm,
    BC1UnormSrgb,
    BC2Unorm,
    BC2UnormSrgb,
    BC3Unorm,
    BC3UnormSrgb,
    BC4Unorm,
    BC5Unorm,
    BC6HUf16,
    BC7Unorm,
    BC7UnormSrgb
}

public enum DxShaderStage
{
    Vertex,
    Pixel,
    Geometry,
    Compute
}

[Flags]
public enum DxShaderStageFlags
{
    None = 0,
    Vertex = 1 << 0,
    Pixel = 1 << 1,
    Geometry = 1 << 2,
    Compute = 1 << 3,
    AllGraphics = Vertex | Pixel | Geometry,
    All = Vertex | Pixel | Geometry | Compute
}

public enum DxShaderSourceKind
{
    Wgsl,
    HlslText,
    HlslBytecode
}

public enum DxBindingLayoutMode
{
    Flat512,
    CompactWebGpu
}

public enum DxPrimitiveTopology
{
    Undefined,
    PointList,
    LineList,
    LineStrip,
    TriangleList,
    TriangleStrip
}

[Flags]
public enum DxBufferUsage
{
    None = 0,
    Vertex = 1 << 0,
    Index = 1 << 1,
    Constant = 1 << 2,
    Structured = 1 << 3,
    ShaderResource = 1 << 4,
    UnorderedAccess = 1 << 5,
    CopySource = 1 << 6,
    CopyDestination = 1 << 7,
    IndirectArguments = 1 << 8
}

[Flags]
public enum DxCpuAccessFlags
{
    None = 0,
    Read = 1 << 0,
    Write = 1 << 1
}

public enum DxMapMode
{
    Read,
    Write,
    ReadWrite,
    WriteDiscard,
    WriteNoOverwrite
}

[Flags]
public enum DxMapFlags
{
    None = 0,
    DoNotWait = 1 << 0
}

[Flags]
public enum DxTextureUsage
{
    None = 0,
    ShaderResource = 1 << 0,
    RenderTarget = 1 << 1,
    DepthStencil = 1 << 2,
    UnorderedAccess = 1 << 3,
    CopySource = 1 << 4,
    CopyDestination = 1 << 5,
    Present = 1 << 6
}

public enum DxPresentMode
{
    Immediate,
    Fifo,
    Mailbox
}

public enum DxSwapChainColorSpace
{
    Srgb,
    Hdr10Pq,
    ScRgbLinear
}

public enum DxIndexFormat
{
    UInt16,
    UInt32
}

public enum DxInputClassification
{
    PerVertexData,
    PerInstanceData
}

public enum DxFillMode
{
    Solid,
    Wireframe
}

public enum DxCullMode
{
    None,
    Front,
    Back
}

public enum DxFrontFace
{
    CounterClockwise,
    Clockwise
}

public enum DxComparisonFunction
{
    Never,
    Less,
    Equal,
    LessEqual,
    Greater,
    NotEqual,
    GreaterEqual,
    Always
}

public enum DxDepthWriteMask
{
    Zero,
    All
}

public enum DxStencilOperation
{
    Keep,
    Zero,
    Replace,
    IncrementSaturate,
    DecrementSaturate,
    Invert,
    Increment,
    Decrement
}

[Flags]
public enum DxDepthStencilClearFlags
{
    None = 0,
    Depth = 1 << 0,
    Stencil = 1 << 1,
    DepthStencil = Depth | Stencil
}

public enum DxBlendFactor
{
    Zero,
    One,
    SourceColor,
    InverseSourceColor,
    SourceAlpha,
    InverseSourceAlpha,
    DestinationColor,
    InverseDestinationColor,
    DestinationAlpha,
    InverseDestinationAlpha,
    BlendFactor,
    InverseBlendFactor
}

public enum DxBlendOperation
{
    Add,
    Subtract,
    ReverseSubtract,
    Min,
    Max
}

[Flags]
public enum DxColorWriteMask
{
    None = 0,
    Red = 1 << 0,
    Green = 1 << 1,
    Blue = 1 << 2,
    Alpha = 1 << 3,
    All = Red | Green | Blue | Alpha
}

public enum DxResourceViewDimension
{
    Unknown,
    Buffer,
    Texture2D,
    Texture2DArray,
    Texture3D,
    Texture1D,
    TextureCube,
    TextureCubeArray,
    Texture2DMS
}

public enum DxUnorderedAccessViewAccess
{
    WriteOnly,
    ReadOnly,
    ReadWrite
}

public enum DxFilter
{
    MinMagMipPoint,
    MinMagMipLinear,
    Anisotropic,
    ComparisonMinMagMipLinear
}

public enum DxTextureAddressMode
{
    Wrap,
    Mirror,
    Clamp,
    Border
}

using ProGPU.Backend;
using Silk.NET.WebGPU;

namespace ProGPU.DirectX;

internal static class ProGpuDirectXFormatConverter
{
    public static TextureFormat ToTextureFormat(DxResourceFormat format)
    {
        return format switch
        {
            DxResourceFormat.R8Unorm => TextureFormat.R8Unorm,
            DxResourceFormat.R8G8Unorm => TextureFormat.RG8Unorm,
            DxResourceFormat.R8G8B8A8Unorm => TextureFormat.Rgba8Unorm,
            DxResourceFormat.R8G8B8A8UnormSrgb => TextureFormat.Rgba8UnormSrgb,
            DxResourceFormat.B8G8R8A8Unorm => TextureFormat.Bgra8Unorm,
            DxResourceFormat.B8G8R8A8UnormSrgb => TextureFormat.Bgra8UnormSrgb,
            DxResourceFormat.R16Unorm => TextureFormat.R16Uint,
            DxResourceFormat.R16UInt => TextureFormat.R16Uint,
            DxResourceFormat.R16SInt => TextureFormat.R16Sint,
            DxResourceFormat.R16Float => TextureFormat.R16float,
            DxResourceFormat.R16G16Float => TextureFormat.RG16float,
            DxResourceFormat.R16G16B16A16Float => TextureFormat.Rgba16float,
            DxResourceFormat.R16G16B16A16Unorm => TextureFormat.Rgba16Uint,
            DxResourceFormat.R10G10B10A2Unorm => TextureFormat.Rgb10A2Unorm,
            DxResourceFormat.R11G11B10Float => TextureFormat.RG11B10Ufloat,
            DxResourceFormat.R32Float => TextureFormat.R32float,
            DxResourceFormat.R32UInt => TextureFormat.R32Uint,
            DxResourceFormat.R32SInt => TextureFormat.R32Sint,
            DxResourceFormat.R32G32Float => TextureFormat.RG32float,
            DxResourceFormat.R32G32UInt => TextureFormat.RG32Uint,
            DxResourceFormat.R32G32SInt => TextureFormat.RG32Sint,
            DxResourceFormat.R32G32B32A32Float => TextureFormat.Rgba32float,
            DxResourceFormat.R32G32B32A32UInt => TextureFormat.Rgba32Uint,
            DxResourceFormat.R32G32B32A32SInt => TextureFormat.Rgba32Sint,
            DxResourceFormat.D16Unorm => TextureFormat.Depth16Unorm,
            DxResourceFormat.D24UnormS8UInt => TextureFormat.Depth24PlusStencil8,
            DxResourceFormat.D32Float => TextureFormat.Depth32float,
            DxResourceFormat.D32FloatS8X24UInt => TextureFormat.Depth32floatStencil8,
            DxResourceFormat.BC1Unorm => TextureFormat.BC1RgbaUnorm,
            DxResourceFormat.BC1UnormSrgb => TextureFormat.BC1RgbaUnormSrgb,
            DxResourceFormat.BC2Unorm => TextureFormat.BC2RgbaUnorm,
            DxResourceFormat.BC2UnormSrgb => TextureFormat.BC2RgbaUnormSrgb,
            DxResourceFormat.BC3Unorm => TextureFormat.BC3RgbaUnorm,
            DxResourceFormat.BC3UnormSrgb => TextureFormat.BC3RgbaUnormSrgb,
            DxResourceFormat.BC4Unorm => TextureFormat.BC4RUnorm,
            DxResourceFormat.BC5Unorm => TextureFormat.BC5RGUnorm,
            DxResourceFormat.BC6HUf16 => TextureFormat.BC6HrgbUfloat,
            DxResourceFormat.BC7Unorm => TextureFormat.BC7RgbaUnorm,
            DxResourceFormat.BC7UnormSrgb => TextureFormat.BC7RgbaUnormSrgb,
            _ => throw new NotSupportedException($"DirectX resource format {format} does not map to a WebGPU texture format.")
        };
    }

    public static bool IsDepthFormat(DxResourceFormat format)
    {
        return format is
            DxResourceFormat.D16Unorm or
            DxResourceFormat.D24UnormS8UInt or
            DxResourceFormat.D32Float or
            DxResourceFormat.D32FloatS8X24UInt;
    }

    public static bool HasStencilAspect(DxResourceFormat format)
    {
        return format is
            DxResourceFormat.D24UnormS8UInt or
            DxResourceFormat.D32FloatS8X24UInt;
    }

    public static bool IsUnsignedIntegerFormat(DxResourceFormat format)
    {
        return format is
            DxResourceFormat.R16Unorm or
            DxResourceFormat.R16UInt or
            DxResourceFormat.R16G16B16A16Unorm or
            DxResourceFormat.R32UInt or
            DxResourceFormat.R32G32UInt or
            DxResourceFormat.R32G32B32UInt or
            DxResourceFormat.R32G32B32A32UInt;
    }

    public static bool IsSignedIntegerFormat(DxResourceFormat format)
    {
        return format is
            DxResourceFormat.R16SInt or
            DxResourceFormat.R32SInt or
            DxResourceFormat.R32G32SInt or
            DxResourceFormat.R32G32B32SInt or
            DxResourceFormat.R32G32B32A32SInt;
    }

    public static bool IsUnfilterableFloatFormat(DxResourceFormat format)
    {
        return format is
            DxResourceFormat.R32Float or
            DxResourceFormat.R32G32Float or
            DxResourceFormat.R32G32B32A32Float;
    }

    public static bool IsSrgbFormat(DxResourceFormat format)
    {
        return format is
            DxResourceFormat.R8G8B8A8UnormSrgb or
            DxResourceFormat.B8G8R8A8UnormSrgb or
            DxResourceFormat.BC1UnormSrgb or
            DxResourceFormat.BC2UnormSrgb or
            DxResourceFormat.BC3UnormSrgb or
            DxResourceFormat.BC7UnormSrgb;
    }

    public static bool IsCompressedFormat(DxResourceFormat format)
    {
        return format is
            DxResourceFormat.BC1Unorm or
            DxResourceFormat.BC1UnormSrgb or
            DxResourceFormat.BC2Unorm or
            DxResourceFormat.BC2UnormSrgb or
            DxResourceFormat.BC3Unorm or
            DxResourceFormat.BC3UnormSrgb or
            DxResourceFormat.BC4Unorm or
            DxResourceFormat.BC5Unorm or
            DxResourceFormat.BC6HUf16 or
            DxResourceFormat.BC7Unorm or
            DxResourceFormat.BC7UnormSrgb;
    }

    public static TextureUsage ToTextureUsage(DxTextureUsage usage, DxCpuAccessFlags cpuAccess = DxCpuAccessFlags.None)
    {
        var result = TextureUsage.None;
        if ((usage & DxTextureUsage.ShaderResource) != 0)
        {
            result |= TextureUsage.TextureBinding;
        }

        if ((usage & (DxTextureUsage.RenderTarget | DxTextureUsage.DepthStencil | DxTextureUsage.Present)) != 0)
        {
            result |= TextureUsage.RenderAttachment;
        }

        if ((usage & DxTextureUsage.UnorderedAccess) != 0)
        {
            result |= TextureUsage.StorageBinding;
        }

        if ((usage & DxTextureUsage.CopySource) != 0)
        {
            result |= TextureUsage.CopySrc;
        }

        if ((usage & DxTextureUsage.CopyDestination) != 0)
        {
            result |= TextureUsage.CopyDst;
        }

        if ((cpuAccess & DxCpuAccessFlags.Read) != 0)
        {
            result |= TextureUsage.CopySrc;
        }

        if ((cpuAccess & DxCpuAccessFlags.Write) != 0)
        {
            result |= TextureUsage.CopyDst;
        }

        return result == TextureUsage.None
            ? TextureUsage.TextureBinding | TextureUsage.CopyDst
            : result;
    }

    public static BufferUsage ToBufferUsage(DxBufferUsage usage, DxCpuAccessFlags cpuAccess = DxCpuAccessFlags.None)
    {
        var result = BufferUsage.None;
        if ((usage & DxBufferUsage.Vertex) != 0)
        {
            result |= BufferUsage.Vertex;
        }

        if ((usage & DxBufferUsage.Index) != 0)
        {
            result |= BufferUsage.Index;
        }

        if ((usage & DxBufferUsage.Constant) != 0)
        {
            result |= BufferUsage.Uniform;
        }

        if ((usage & (DxBufferUsage.Structured | DxBufferUsage.ShaderResource | DxBufferUsage.UnorderedAccess)) != 0)
        {
            result |= BufferUsage.Storage;
        }

        if ((usage & DxBufferUsage.IndirectArguments) != 0)
        {
            result |= BufferUsage.Indirect;
        }

        if ((usage & DxBufferUsage.CopySource) != 0 &&
            (cpuAccess & DxCpuAccessFlags.Read) == 0)
        {
            result |= BufferUsage.CopySrc;
        }

        if ((usage & DxBufferUsage.CopyDestination) != 0)
        {
            result |= BufferUsage.CopyDst;
        }

        if ((cpuAccess & DxCpuAccessFlags.Read) != 0)
        {
            result |= BufferUsage.MapRead | BufferUsage.CopyDst;
        }

        if ((cpuAccess & DxCpuAccessFlags.Write) != 0)
        {
            result |= BufferUsage.CopyDst;
        }

        return result == BufferUsage.None
            ? BufferUsage.Vertex | BufferUsage.CopyDst
            : result;
    }

    public static PrimitiveTopology ToPrimitiveTopology(DxPrimitiveTopology topology)
    {
        return topology switch
        {
            DxPrimitiveTopology.PointList => PrimitiveTopology.PointList,
            DxPrimitiveTopology.LineList => PrimitiveTopology.LineList,
            DxPrimitiveTopology.LineStrip => PrimitiveTopology.LineStrip,
            DxPrimitiveTopology.TriangleStrip => PrimitiveTopology.TriangleStrip,
            _ => PrimitiveTopology.TriangleList
        };
    }

    public static VertexFormat ToVertexFormat(DxResourceFormat format)
    {
        return format switch
        {
            DxResourceFormat.R8G8Unorm => VertexFormat.Unorm8x2,
            DxResourceFormat.R8G8B8A8Unorm or DxResourceFormat.R8G8B8A8UnormSrgb => VertexFormat.Unorm8x4,
            DxResourceFormat.B8G8R8A8Unorm or DxResourceFormat.B8G8R8A8UnormSrgb => VertexFormat.Unorm8x4,
            DxResourceFormat.R16G16Float => VertexFormat.Float16x2,
            DxResourceFormat.R16G16B16A16Float => VertexFormat.Float16x4,
            DxResourceFormat.R16G16B16A16Unorm => VertexFormat.Unorm16x4,
            DxResourceFormat.R32Float => VertexFormat.Float32,
            DxResourceFormat.R32UInt => VertexFormat.Uint32,
            DxResourceFormat.R32SInt => VertexFormat.Sint32,
            DxResourceFormat.R32G32Float => VertexFormat.Float32x2,
            DxResourceFormat.R32G32UInt => VertexFormat.Uint32x2,
            DxResourceFormat.R32G32SInt => VertexFormat.Sint32x2,
            DxResourceFormat.R32G32B32Float => VertexFormat.Float32x3,
            DxResourceFormat.R32G32B32UInt => VertexFormat.Uint32x3,
            DxResourceFormat.R32G32B32SInt => VertexFormat.Sint32x3,
            DxResourceFormat.R32G32B32A32Float => VertexFormat.Float32x4,
            DxResourceFormat.R32G32B32A32UInt => VertexFormat.Uint32x4,
            DxResourceFormat.R32G32B32A32SInt => VertexFormat.Sint32x4,
            _ => throw new NotSupportedException($"DirectX resource format {format} does not map to a WebGPU vertex format.")
        };
    }

    public static bool IsSupportedVertexFormat(DxResourceFormat format)
    {
        return format is
            DxResourceFormat.R8G8Unorm or
            DxResourceFormat.R8G8B8A8Unorm or
            DxResourceFormat.R8G8B8A8UnormSrgb or
            DxResourceFormat.B8G8R8A8Unorm or
            DxResourceFormat.B8G8R8A8UnormSrgb or
            DxResourceFormat.R16G16Float or
            DxResourceFormat.R16G16B16A16Float or
            DxResourceFormat.R16G16B16A16Unorm or
            DxResourceFormat.R32Float or
            DxResourceFormat.R32UInt or
            DxResourceFormat.R32SInt or
            DxResourceFormat.R32G32Float or
            DxResourceFormat.R32G32UInt or
            DxResourceFormat.R32G32SInt or
            DxResourceFormat.R32G32B32Float or
            DxResourceFormat.R32G32B32UInt or
            DxResourceFormat.R32G32B32SInt or
            DxResourceFormat.R32G32B32A32Float or
            DxResourceFormat.R32G32B32A32UInt or
            DxResourceFormat.R32G32B32A32SInt;
    }

    public static uint GetVertexFormatSizeInBytes(DxResourceFormat format)
    {
        return format switch
        {
            DxResourceFormat.R8Unorm => 1,
            DxResourceFormat.R8G8Unorm => 2,
            DxResourceFormat.R8G8B8A8Unorm or DxResourceFormat.R8G8B8A8UnormSrgb => 4,
            DxResourceFormat.B8G8R8A8Unorm or DxResourceFormat.B8G8R8A8UnormSrgb => 4,
            DxResourceFormat.R16Float or DxResourceFormat.R16Unorm or DxResourceFormat.R16UInt or DxResourceFormat.R16SInt or DxResourceFormat.D16Unorm => 2,
            DxResourceFormat.R16G16Float => 4,
            DxResourceFormat.R16G16B16A16Float or DxResourceFormat.R16G16B16A16Unorm => 8,
            DxResourceFormat.R10G10B10A2Unorm or DxResourceFormat.R11G11B10Float => 4,
            DxResourceFormat.R32Float => 4,
            DxResourceFormat.R32UInt or DxResourceFormat.R32SInt => 4,
            DxResourceFormat.R32G32Float => 8,
            DxResourceFormat.R32G32UInt or DxResourceFormat.R32G32SInt => 8,
            DxResourceFormat.R32G32B32Float => 12,
            DxResourceFormat.R32G32B32UInt or DxResourceFormat.R32G32B32SInt => 12,
            DxResourceFormat.R32G32B32A32Float => 16,
            DxResourceFormat.R32G32B32A32UInt or DxResourceFormat.R32G32B32A32SInt => 16,
            DxResourceFormat.D24UnormS8UInt or DxResourceFormat.D32Float => 4,
            DxResourceFormat.D32FloatS8X24UInt => 8,
            _ => 16
        };
    }

    public static VertexStepMode ToVertexStepMode(DxInputClassification classification)
    {
        return classification == DxInputClassification.PerInstanceData
            ? VertexStepMode.Instance
            : VertexStepMode.Vertex;
    }

    public static IndexFormat ToIndexFormat(DxIndexFormat format)
    {
        return format == DxIndexFormat.UInt16
            ? IndexFormat.Uint16
            : IndexFormat.Uint32;
    }

    public static CullMode ToCullMode(DxCullMode mode)
    {
        return mode switch
        {
            DxCullMode.Front => CullMode.Front,
            DxCullMode.Back => CullMode.Back,
            _ => CullMode.None
        };
    }

    public static FrontFace ToFrontFace(DxFrontFace frontFace)
    {
        return frontFace == DxFrontFace.Clockwise
            ? FrontFace.CW
            : FrontFace.Ccw;
    }

    public static CompareFunction ToCompareFunction(DxComparisonFunction comparison)
    {
        return comparison switch
        {
            DxComparisonFunction.Never => CompareFunction.Never,
            DxComparisonFunction.Less => CompareFunction.Less,
            DxComparisonFunction.Equal => CompareFunction.Equal,
            DxComparisonFunction.LessEqual => CompareFunction.LessEqual,
            DxComparisonFunction.Greater => CompareFunction.Greater,
            DxComparisonFunction.NotEqual => CompareFunction.NotEqual,
            DxComparisonFunction.GreaterEqual => CompareFunction.GreaterEqual,
            _ => CompareFunction.Always
        };
    }

    public static StencilOperation ToStencilOperation(DxStencilOperation operation)
    {
        return operation switch
        {
            DxStencilOperation.Zero => StencilOperation.Zero,
            DxStencilOperation.Replace => StencilOperation.Replace,
            DxStencilOperation.IncrementSaturate => StencilOperation.IncrementClamp,
            DxStencilOperation.DecrementSaturate => StencilOperation.DecrementClamp,
            DxStencilOperation.Invert => StencilOperation.Invert,
            DxStencilOperation.Increment => StencilOperation.IncrementWrap,
            DxStencilOperation.Decrement => StencilOperation.DecrementWrap,
            _ => StencilOperation.Keep
        };
    }

    public static StorageTextureAccess ToStorageTextureAccess(DxUnorderedAccessViewAccess access)
    {
        return access switch
        {
            DxUnorderedAccessViewAccess.ReadOnly => StorageTextureAccess.ReadOnly,
            DxUnorderedAccessViewAccess.ReadWrite => StorageTextureAccess.ReadWrite,
            _ => StorageTextureAccess.WriteOnly
        };
    }

    public static BlendFactor ToBlendFactor(DxBlendFactor factor)
    {
        return factor switch
        {
            DxBlendFactor.Zero => BlendFactor.Zero,
            DxBlendFactor.One => BlendFactor.One,
            DxBlendFactor.SourceColor => BlendFactor.Src,
            DxBlendFactor.InverseSourceColor => BlendFactor.OneMinusSrc,
            DxBlendFactor.SourceAlpha => BlendFactor.SrcAlpha,
            DxBlendFactor.InverseSourceAlpha => BlendFactor.OneMinusSrcAlpha,
            DxBlendFactor.DestinationColor => BlendFactor.Dst,
            DxBlendFactor.InverseDestinationColor => BlendFactor.OneMinusDst,
            DxBlendFactor.DestinationAlpha => BlendFactor.DstAlpha,
            DxBlendFactor.InverseDestinationAlpha => BlendFactor.OneMinusDstAlpha,
            DxBlendFactor.BlendFactor => BlendFactor.Constant,
            DxBlendFactor.InverseBlendFactor => BlendFactor.OneMinusConstant,
            _ => BlendFactor.One
        };
    }

    public static BlendOperation ToBlendOperation(DxBlendOperation operation)
    {
        return operation switch
        {
            DxBlendOperation.Subtract => BlendOperation.Subtract,
            DxBlendOperation.ReverseSubtract => BlendOperation.ReverseSubtract,
            DxBlendOperation.Min => BlendOperation.Min,
            DxBlendOperation.Max => BlendOperation.Max,
            _ => BlendOperation.Add
        };
    }

    public static ColorWriteMask ToColorWriteMask(DxColorWriteMask mask)
    {
        var result = ColorWriteMask.None;
        if ((mask & DxColorWriteMask.Red) != 0)
        {
            result |= ColorWriteMask.Red;
        }

        if ((mask & DxColorWriteMask.Green) != 0)
        {
            result |= ColorWriteMask.Green;
        }

        if ((mask & DxColorWriteMask.Blue) != 0)
        {
            result |= ColorWriteMask.Blue;
        }

        if ((mask & DxColorWriteMask.Alpha) != 0)
        {
            result |= ColorWriteMask.Alpha;
        }

        return result;
    }

    public static FilterMode ToFilterMode(DxFilter filter)
    {
        return filter == DxFilter.MinMagMipPoint
            ? FilterMode.Nearest
            : FilterMode.Linear;
    }

    public static MipmapFilterMode ToMipmapFilterMode(DxFilter filter)
    {
        return filter == DxFilter.MinMagMipPoint
            ? MipmapFilterMode.Nearest
            : MipmapFilterMode.Linear;
    }

    public static AddressMode ToAddressMode(DxTextureAddressMode mode)
    {
        return mode switch
        {
            DxTextureAddressMode.Wrap => AddressMode.Repeat,
            DxTextureAddressMode.Mirror => AddressMode.MirrorRepeat,
            _ => AddressMode.ClampToEdge
        };
    }

    public static GpuTextureAlphaMode ToTextureAlphaMode(DxResourceFormat format)
    {
        return GpuTextureAlphaMode.Straight;
    }
}

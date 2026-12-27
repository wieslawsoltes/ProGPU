using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Direct2D;

internal static unsafe partial class ProGpuDirect2DPortableNative
{
    internal const string LibraryName = "progpu_native_direct2d_portable";
    internal const uint AbiVersion = 1U;
    internal const string LibraryPathEnvironmentVariable =
        "PROGPU_NATIVE_DIRECT2D_PORTABLE_LIBRARY";

    static ProGpuDirect2DPortableNative()
    {
        NativeLibrary.SetDllImportResolver(
            typeof(ProGpuDirect2DPortableNative).Assembly,
            ResolvePortableLibrary);
    }

    private static nint ResolvePortableLibrary(
        string libraryName,
        Assembly assembly,
        DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.Ordinal))
        {
            return 0;
        }

        string? overridePath = Environment.GetEnvironmentVariable(
            LibraryPathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overridePath) &&
            NativeLibrary.TryLoad(overridePath, out nint overrideHandle))
        {
            return overrideHandle;
        }

        string fileName = GetPlatformLibraryFileName();
        string baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrEmpty(baseDir))
        {
            string directCandidate = Path.Combine(baseDir, fileName);
            if (File.Exists(directCandidate) &&
                NativeLibrary.TryLoad(directCandidate, out nint directHandle))
            {
                return directHandle;
            }

            string ridCandidate = Path.Combine(
                baseDir,
                "runtimes",
                RuntimeInformation.RuntimeIdentifier,
                "native",
                fileName);
            if (File.Exists(ridCandidate) &&
                NativeLibrary.TryLoad(ridCandidate, out nint ridHandle))
            {
                return ridHandle;
            }
        }

        if (NativeLibrary.TryLoad(libraryName, assembly, searchPath, out nint defaultHandle))
        {
            return defaultHandle;
        }

        return 0;
    }

    private static string GetPlatformLibraryFileName()
    {
        if (OperatingSystem.IsWindows())
        {
            return $"{LibraryName}.dll";
        }
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst())
        {
            return $"lib{LibraryName}.dylib";
        }
        return $"lib{LibraryName}.so";
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeGuid
    {
        internal uint Data1;
        internal ushort Data2;
        internal ushort Data3;
        internal ulong Data4;

        internal static NativeGuid FromGuid(Guid value)
        {
            Span<byte> bytes = stackalloc byte[16];
            if (!value.TryWriteBytes(bytes))
            {
                throw new InvalidOperationException("Failed to serialize GUID.");
            }
            return new NativeGuid
            {
                Data1 = BinaryPrimitives.ReadUInt32LittleEndian(bytes),
                Data2 = BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]),
                Data3 = BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]),
                Data4 = BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..])
            };
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeColor
    {
        internal float R;
        internal float G;
        internal float B;
        internal float A;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint
    {
        internal float X;
        internal float Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        internal float Left;
        internal float Top;
        internal float Right;
        internal float Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeMatrix3x2
    {
        internal float M11;
        internal float M12;
        internal float M21;
        internal float M22;
        internal float M31;
        internal float M32;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeGradientStop
    {
        internal float Position;
        internal NativeColor Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePointDescription
    {
        internal NativePoint Point;
        internal NativePoint UnitTangent;
        internal uint EndSegment;
        internal uint EndFigure;
        internal float LengthToEndSegment;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeSceneSummary
    {
        internal ulong SceneId;
        internal ulong Generation;
        internal uint DrawCount;
        internal int HasClear;
        internal NativeColor ClearColor;
    }

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_direct2d_portable_get_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint GetAbiVersion();

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_factory_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus FactoryCreate(
        nint* outFactory,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_factory_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FactoryDestroy(nint factory);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_device_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DeviceCreate(
        nint factory,
        nint* outDevice,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_device_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DeviceDestroy(nint device);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_for_scene")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateForScene(
        nint device,
        ulong sceneId,
        ulong generation,
        uint pixelWidth,
        uint pixelHeight,
        float dpiX,
        float dpiY,
        uint dxgiFormat,
        uint alphaMode,
        nint* outDc,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DcDestroy(nint dc);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_begin_draw")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcBeginDraw(nint dc);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_end_draw")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcEndDraw(
        nint dc,
        ulong* outTag1,
        ulong* outTag2,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_clear")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcClear(
        nint dc,
        NativeColor* color);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_set_transform")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcSetTransform(
        nint dc,
        NativeMatrix3x2* transform);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_get_transform")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcGetTransform(
        nint dc,
        NativeMatrix3x2* outTransform);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_set_antialias_mode")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcSetAntialiasMode(
        nint dc,
        uint antialiasMode);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_set_text_antialias_mode")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcSetTextAntialiasMode(
        nint dc,
        uint textAntialiasMode);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_set_unit_mode")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcSetUnitMode(
        nint dc,
        uint unitMode);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_get_unit_mode")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcGetUnitMode(
        nint dc,
        uint* outUnitMode);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_set_primitive_blend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcSetPrimitiveBlend(
        nint dc,
        uint primitiveBlend);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_get_primitive_blend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcGetPrimitiveBlend(
        nint dc,
        uint* outPrimitiveBlend);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_set_dpi")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcSetDpi(
        nint dc,
        float dpiX,
        float dpiY);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_get_dpi")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcGetDpi(
        nint dc,
        float* outDpiX,
        float* outDpiY);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_set_tags")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcSetTags(
        nint dc,
        ulong tag1,
        ulong tag2);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_get_tags")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcGetTags(
        nint dc,
        ulong* outTag1,
        ulong* outTag2);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_push_axis_aligned_clip")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcPushAxisAlignedClip(
        nint dc,
        NativeRect* clipRect,
        uint antialiasMode);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_pop_axis_aligned_clip")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcPopAxisAlignedClip(nint dc);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_layer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateLayer(
        nint dc,
        float width,
        float height,
        nint* outLayer,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_layer_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void LayerDestroy(nint layer);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_push_layer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcPushLayer(
        nint dc,
        NativeRect* contentBounds,
        nint geometricMask,
        uint maskAntialiasMode,
        NativeMatrix3x2* maskTransform,
        float opacity,
        nint opacityBrush,
        uint layerOptions,
        nint layer);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_pop_layer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcPopLayer(nint dc);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_solid_color_brush")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateSolidColorBrush(
        nint dc,
        NativeColor* color,
        float opacity,
        NativeMatrix3x2* transform,
        nint* outBrush,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_linear_gradient_brush")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateLinearGradientBrush(
        nint dc,
        NativePoint startPoint,
        NativePoint endPoint,
        NativeGradientStop* stops,
        uint stopCount,
        uint gammaMode,
        uint extendMode,
        float opacity,
        NativeMatrix3x2* transform,
        nint* outBrush,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_radial_gradient_brush")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateRadialGradientBrush(
        nint dc,
        NativePoint center,
        NativePoint originOffset,
        float radiusX,
        float radiusY,
        NativeGradientStop* stops,
        uint stopCount,
        uint gammaMode,
        uint extendMode,
        float opacity,
        NativeMatrix3x2* transform,
        nint* outBrush,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_bitmap_brush")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateBitmapBrush(
        nint dc,
        nint bitmap,
        uint extendModeX,
        uint extendModeY,
        uint interpolationMode,
        float opacity,
        NativeMatrix3x2* transform,
        nint* outBrush,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_image_brush_from_command_list")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateImageBrushFromCommandList(
        nint dc,
        nint commandList,
        NativeRect* sourceRect,
        uint extendModeX,
        uint extendModeY,
        uint interpolationMode,
        float opacity,
        NativeMatrix3x2* transform,
        nint* outBrush,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_image_brush_from_effect")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateImageBrushFromEffect(
        nint dc,
        nint effect,
        NativeRect* sourceRect,
        uint extendModeX,
        uint extendModeY,
        uint interpolationMode,
        float opacity,
        NativeMatrix3x2* transform,
        nint* outBrush,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_brush_set_opacity")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus BrushSetOpacity(
        nint brush,
        float opacity);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_brush_set_transform")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus BrushSetTransform(
        nint brush,
        NativeMatrix3x2* transform);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_brush_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void BrushDestroy(nint brush);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_factory_create_stroke_style")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus FactoryCreateStrokeStyle(
        nint factory,
        uint startCap,
        uint endCap,
        uint dashCap,
        uint lineJoin,
        float miterLimit,
        uint dashStyle,
        float dashOffset,
        uint transformType,
        float* dashes,
        uint dashCount,
        nint* outStyle,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_stroke_style_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void StrokeStyleDestroy(nint style);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_bitmap")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateBitmap(
        nint dc,
        uint pixelWidth,
        uint pixelHeight,
        void* pixels,
        uint pitch,
        uint dxgiFormat,
        uint alphaMode,
        float dpiX,
        float dpiY,
        uint bitmapOptions,
        nint* outBitmap,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_bitmap_from_encoded_image")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateBitmapFromEncodedImage(
        nint dc,
        byte* encodedBytes,
        nuint encodedSize,
        nint* outBitmap,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_bitmap_get_pixel_size")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus BitmapGetPixelSize(
        nint bitmap,
        uint* outWidth,
        uint* outHeight);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_bitmap_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void BitmapDestroy(nint bitmap);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_command_list")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateCommandList(
        nint dc,
        nint* outCommandList,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_command_list_close")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus CommandListClose(
        nint commandList,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_command_list_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void CommandListDestroy(nint commandList);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_set_target_command_list")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcSetTargetCommandList(
        nint dc,
        nint commandList);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_create_effect")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcCreateEffect(
        nint dc,
        NativeGuid* effectClsid,
        nint* outEffect,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_effect_set_input_bitmap")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus EffectSetInputBitmap(
        nint effect,
        uint index,
        nint bitmap);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_effect_set_input_command_list")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus EffectSetInputCommandList(
        nint effect,
        uint index,
        nint commandList);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_effect_set_input_effect")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus EffectSetInputEffect(
        nint effect,
        uint index,
        nint inputEffect);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_effect_set_float")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus EffectSetFloat(
        nint effect,
        uint propertyIndex,
        float value,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_effect_set_uint32")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus EffectSetUInt32(
        nint effect,
        uint propertyIndex,
        uint value,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_effect_set_int32")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus EffectSetInt32(
        nint effect,
        uint propertyIndex,
        int value,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_effect_set_bool")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus EffectSetBool(
        nint effect,
        uint propertyIndex,
        int value,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_effect_set_vector4")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus EffectSetVector4(
        nint effect,
        uint propertyIndex,
        float x,
        float y,
        float z,
        float w,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_effect_set_matrix_3x2")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus EffectSetMatrix3x2(
        nint effect,
        uint propertyIndex,
        NativeMatrix3x2* matrix,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_effect_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EffectDestroy(nint effect);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_factory_create_path_geometry")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus FactoryCreatePathGeometry(
        nint factory,
        nint* outPath,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_path_open")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus PathOpen(
        nint path,
        uint fillMode,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_path_begin_figure")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus PathBeginFigure(
        nint path,
        NativePoint startPoint,
        int filled);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_path_add_line")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus PathAddLine(
        nint path,
        NativePoint point);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_path_add_quadratic_bezier")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus PathAddQuadraticBezier(
        nint path,
        NativePoint control,
        NativePoint endPoint);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_path_add_cubic_bezier")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus PathAddCubicBezier(
        nint path,
        NativePoint control1,
        NativePoint control2,
        NativePoint endPoint);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_path_end_figure")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus PathEndFigure(
        nint path,
        int closed);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_path_close")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus PathClose(
        nint path,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_path_compute_length")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus PathComputeLength(
        nint path,
        NativeMatrix3x2* worldTransform,
        float* outLength,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_path_compute_point_and_segment_at_length")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus PathComputePointAndSegmentAtLength(
        nint path,
        float length,
        uint startSegment,
        NativeMatrix3x2* worldTransform,
        NativePointDescription* outDescription,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_path_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void PathDestroy(nint path);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_font_face_create_from_bytes")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus FontFaceCreateFromBytes(
        byte* fontBytes,
        nuint byteCount,
        uint faceIndex,
        nint* outFontFace,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_font_face_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FontFaceDestroy(nint fontFace);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_draw_text_utf8")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcDrawTextUtf8(
        nint dc,
        byte* utf8Text,
        nuint utf8ByteLength,
        nint fontFace,
        float fontSize,
        NativeRect* layoutRect,
        nint brush,
        uint readingDirection,
        uint flowDirection,
        uint textAlignment,
        uint paragraphAlignment,
        int underline,
        int strikethrough,
        uint drawTextOptions);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_draw_line")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcDrawLine(
        nint dc,
        NativePoint point0,
        NativePoint point1,
        nint brush,
        float strokeWidth,
        nint strokeStyle);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_draw_rectangle")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcDrawRectangle(
        nint dc,
        NativeRect* rect,
        nint brush,
        float strokeWidth,
        nint strokeStyle);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_fill_rectangle")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcFillRectangle(
        nint dc,
        NativeRect* rect,
        nint brush);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_draw_rounded_rectangle")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcDrawRoundedRectangle(
        nint dc,
        NativeRect* rect,
        float radiusX,
        float radiusY,
        nint brush,
        float strokeWidth,
        nint strokeStyle);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_fill_rounded_rectangle")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcFillRoundedRectangle(
        nint dc,
        NativeRect* rect,
        float radiusX,
        float radiusY,
        nint brush);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_draw_ellipse")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcDrawEllipse(
        nint dc,
        NativePoint center,
        float radiusX,
        float radiusY,
        nint brush,
        float strokeWidth,
        nint strokeStyle);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_fill_ellipse")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcFillEllipse(
        nint dc,
        NativePoint center,
        float radiusX,
        float radiusY,
        nint brush);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_draw_path_geometry")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcDrawPathGeometry(
        nint dc,
        nint path,
        nint brush,
        float strokeWidth,
        nint strokeStyle);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_fill_path_geometry")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcFillPathGeometry(
        nint dc,
        nint path,
        nint brush,
        nint opacityBrush);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_draw_bitmap")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcDrawBitmap(
        nint dc,
        nint bitmap,
        NativeRect* destinationRect,
        float opacity,
        uint interpolationMode,
        NativeRect* sourceRect);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_draw_command_list")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcDrawCommandList(
        nint dc,
        nint commandList,
        NativePoint* targetOffset,
        NativeRect* imageRect,
        uint interpolationMode,
        uint compositeMode);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_draw_effect")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcDrawEffect(
        nint dc,
        nint effect,
        NativePoint* targetOffset,
        NativeRect* imageRect,
        uint interpolationMode,
        uint compositeMode);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_get_required_scene_size")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcGetRequiredSceneSize(
        nint dc,
        ulong* outRequiredBytes);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_build_scene")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcBuildScene(
        nint dc,
        void* destination,
        ulong destinationSize,
        ulong* outBytesWritten,
        int* outHResult);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_d2d_portable_dc_get_summary")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ProGpuPortableDirect2DStatus DcGetSummary(
        nint dc,
        NativeSceneSummary* outSummary);
}

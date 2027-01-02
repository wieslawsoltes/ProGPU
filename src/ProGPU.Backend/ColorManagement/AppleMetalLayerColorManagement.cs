using System;
using System.Runtime.InteropServices;
using Silk.NET.WebGPU;

namespace ProGPU.Backend;

/// <summary>
/// AOT-safe, reflection-free Apple CoreGraphics / QuartzCore (<c>CAMetalLayer</c>) and
/// AppKit (<c>NSScreen</c>) EDR/XDR color-management helper for wide-gamut (Display P3,
/// Rec.2020) and Extended Dynamic Range HDR swapchains on macOS and iOS.
/// </summary>
public static unsafe class AppleMetalLayerColorManagement
{
    private const string ObjCLibrary = "/usr/lib/libobjc.A.dylib";
    private const string CoreGraphicsLibrary = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string AppKitLibrary = "/System/Library/Frameworks/AppKit.framework/AppKit";

    // Metal MTLPixelFormat constants
    public const nuint MtlPixelFormatBgra8Unorm = 80;
    public const nuint MtlPixelFormatBgra8UnormSrgb = 81;
    public const nuint MtlPixelFormatRgb10A2Unorm = 90;
    public const nuint MtlPixelFormatRgba16Float = 115;

    /// <summary>
    /// Resolves the canonical CoreGraphics <c>CGColorSpace</c> symbol name for a negotiated
    /// output color space and HDR/EDR state on Apple platforms.
    /// </summary>
    public static string ResolveAppleColorSpaceName(
        ProGpuColorSpace outputColorSpace,
        bool isHdrActive,
        bool isLinearFormat)
    {
        ArgumentNullException.ThrowIfNull(outputColorSpace);

        if (outputColorSpace.Transfer.Kind == ColorTransferFunction.Pq)
        {
            return "kCGColorSpaceITUR_2100_PQ";
        }
        if (outputColorSpace.Transfer.Kind == ColorTransferFunction.Hlg)
        {
            return "kCGColorSpaceITUR_2100_HLG";
        }

        if (isLinearFormat)
        {
            return outputColorSpace.Gamut switch
            {
                ColorGamut.DisplayP3 => "kCGColorSpaceExtendedLinearDisplayP3",
                ColorGamut.Rec2020 => "kCGColorSpaceExtendedLinearITUR_2020",
                _ => "kCGColorSpaceExtendedLinearSRGB"
            };
        }

        if (isHdrActive)
        {
            return outputColorSpace.Gamut switch
            {
                ColorGamut.DisplayP3 => "kCGColorSpaceExtendedDisplayP3",
                ColorGamut.Rec2020 => "kCGColorSpaceITUR_2100_PQ",
                _ => "kCGColorSpaceExtendedSRGB"
            };
        }

        return outputColorSpace.Gamut switch
        {
            ColorGamut.DisplayP3 => "kCGColorSpaceDisplayP3",
            ColorGamut.Rec2020 => "kCGColorSpaceITUR_2020",
            ColorGamut.AdobeRgb => "kCGColorSpaceAdobeRGB1998",
            _ => "kCGColorSpaceSRGB"
        };
    }

    /// <summary>
    /// Maps a WebGPU swapchain <see cref="TextureFormat"/> to the corresponding Apple <c>MTLPixelFormat</c>.
    /// </summary>
    public static nuint ResolveMetalPixelFormat(TextureFormat format) => format switch
    {
        TextureFormat.Rgba16float => MtlPixelFormatRgba16Float,
        TextureFormat.Rgb10A2Unorm => MtlPixelFormatRgb10A2Unorm,
        TextureFormat.Bgra8UnormSrgb => MtlPixelFormatBgra8UnormSrgb,
        _ => MtlPixelFormatBgra8Unorm
    };

    /// <summary>
    /// Applies pixel format, <c>wantsExtendedDynamicRangeContent</c>, and <c>colorspace</c>
    /// to a live <c>CAMetalLayer*</c> on macOS or iOS. No-op returning false on non-Apple OSes.
    /// </summary>
    public static bool TryConfigureMetalLayer(nint metalLayer, in SwapChainColorState state)
    {
        if (metalLayer == 0 || (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS()))
        {
            return false;
        }

        try
        {
            if (!NativeLibrary.TryLoad(CoreGraphicsLibrary, out nint cgHandle))
            {
                return false;
            }

            nint cgColorSpace = 0;
            if (TryCreateNamedColorSpace(cgHandle, state.AppleColorSpaceName, out cgColorSpace) ||
                TryCreateNamedColorSpace(cgHandle, "kCGColorSpaceExtendedLinearSRGB", out cgColorSpace) ||
                TryCreateNamedColorSpace(cgHandle, "kCGColorSpaceSRGB", out cgColorSpace))
            {
                try
                {
                    // [metalLayer setPixelFormat:...]
                    nint selPixelFormat = SelRegisterName("setPixelFormat:");
                    if (selPixelFormat != 0)
                    {
                        ObjCMsgSendVoidNuint(metalLayer, selPixelFormat, ResolveMetalPixelFormat(state.ConfiguredFormat));
                    }

                    // [metalLayer setWantsExtendedDynamicRangeContent:...] (macOS 10.11+ / iOS 16+)
                    if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOSVersionAtLeast(16))
                    {
                        nint selResponds = SelRegisterName("respondsToSelector:");
                        nint selEdr = SelRegisterName("setWantsExtendedDynamicRangeContent:");
                        if (selResponds != 0 && selEdr != 0 &&
                            ObjCMsgSendBoolPtr(metalLayer, selResponds, selEdr) != 0)
                        {
                            bool enableEdr = state.IsHdrActive ||
                                             (state.IsLinearHardwareFormat && state.OutputColorSpace.IsExtendedRange);
                            ObjCMsgSendVoidBool(metalLayer, selEdr, enableEdr ? (byte)1 : (byte)0);
                        }
                    }

                    // [metalLayer setColorspace:cgColorSpace]
                    nint selColorspace = SelRegisterName("setColorspace:");
                    if (selColorspace != 0)
                    {
                        ObjCMsgSendVoidPtr(metalLayer, selColorspace, cgColorSpace);
                    }

                    return true;
                }
                finally
                {
                    CGColorSpaceRelease(cgColorSpace);
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    /// <summary>
    /// Queries macOS <c>NSScreen.mainScreen</c> for live Apple XDR Extended Dynamic Range headroom
    /// (<c>maximumExtendedDynamicRangeColorComponentValue</c>). Returns false on non-macOS hosts.
    /// </summary>
    public static bool TryQueryMainScreenHdrMetadata(out HdrDisplayMetadata metadata)
    {
        metadata = HdrDisplayMetadata.Sdr;
        if (!OperatingSystem.IsMacOS())
        {
            return false;
        }

        try
        {
            if (!NativeLibrary.TryLoad(AppKitLibrary, out _))
            {
                return false;
            }

            nint nsScreenClass = ObjcGetClass("NSScreen");
            if (nsScreenClass == 0) return false;
            nint mainScreen = ObjCMsgSendPtr(nsScreenClass, SelRegisterName("mainScreen"));
            if (mainScreen == 0) return false;

            nint selResponds = SelRegisterName("respondsToSelector:");
            nint selMaxEdr = SelRegisterName("maximumExtendedDynamicRangeColorComponentValue");
            if (selResponds == 0 || selMaxEdr == 0 ||
                ObjCMsgSendBoolPtr(mainScreen, selResponds, selMaxEdr) == 0)
            {
                return false;
            }

            double headroom = ObjCMsgSendDouble(mainScreen, selMaxEdr);
            if (!double.IsFinite(headroom) || headroom < 1.0)
            {
                headroom = 1.0;
            }

            float paperWhite = HdrDisplayMetadata.DefaultPaperWhiteNits;
            float maxNits = Math.Clamp((float)(paperWhite * headroom), paperWhite, 10000f);
            metadata = new HdrDisplayMetadata(
                PaperWhiteNits: paperWhite,
                MaxLuminanceNits: maxNits,
                MinLuminanceNits: headroom > 1.05 ? 0.001f : 0.05f,
                MaxContentLightLevelNits: maxNits,
                MaxFrameAverageLightLevelNits: MathF.Min(maxNits, 1000f),
                OutputReferenceWhiteNits: paperWhite);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryCreateNamedColorSpace(nint cgHandle, string symbolName, out nint colorSpace)
    {
        colorSpace = 0;
        if (!NativeLibrary.TryGetExport(cgHandle, symbolName, out nint symbolPtr) || symbolPtr == 0)
        {
            return false;
        }
        nint cfStringName = *(nint*)symbolPtr;
        if (cfStringName == 0)
        {
            return false;
        }
        colorSpace = CGColorSpaceCreateWithName(cfStringName);
        return colorSpace != 0;
    }

    [DllImport(CoreGraphicsLibrary)]
    private static extern nint CGColorSpaceCreateWithName(nint name);

    [DllImport(CoreGraphicsLibrary)]
    private static extern void CGColorSpaceRelease(nint space);

    [DllImport(ObjCLibrary, EntryPoint = "sel_registerName", CharSet = CharSet.Ansi)]
    private static extern nint SelRegisterName(string name);

    [DllImport(ObjCLibrary, EntryPoint = "objc_getClass", CharSet = CharSet.Ansi)]
    private static extern nint ObjcGetClass(string name);

    [DllImport(ObjCLibrary, EntryPoint = "objc_msgSend")]
    private static extern nint ObjCMsgSendPtr(nint receiver, nint selector);

    [DllImport(ObjCLibrary, EntryPoint = "objc_msgSend")]
    private static extern byte ObjCMsgSendBoolPtr(nint receiver, nint selector, nint arg);

    [DllImport(ObjCLibrary, EntryPoint = "objc_msgSend")]
    private static extern void ObjCMsgSendVoidPtr(nint receiver, nint selector, nint arg);

    [DllImport(ObjCLibrary, EntryPoint = "objc_msgSend")]
    private static extern void ObjCMsgSendVoidNuint(nint receiver, nint selector, nuint arg);

    [DllImport(ObjCLibrary, EntryPoint = "objc_msgSend")]
    private static extern void ObjCMsgSendVoidBool(nint receiver, nint selector, byte arg);

    [DllImport(ObjCLibrary, EntryPoint = "objc_msgSend")]
    private static extern double ObjCMsgSendDouble(nint receiver, nint selector);
}

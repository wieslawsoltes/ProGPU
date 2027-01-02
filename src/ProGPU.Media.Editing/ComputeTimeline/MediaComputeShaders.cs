using ProGPU.Backend;

namespace ProGPU.Media.Editing;

/// <summary>
/// Embedded WGSL compute shader sources for the ProGPU media compute timeline.
/// All shaders are loaded from embedded resources and cached by reference.
/// </summary>
public static class MediaComputeShaders
{
    public static string LutGrade =>
        ShaderResource.Load(typeof(MediaComputeShaders), "MediaLutGrade.wgsl");

    public static string OpticalFlowDownsample =>
        ShaderResource.Load(typeof(MediaComputeShaders), "MediaOpticalFlowDownsample.wgsl");

    public static string OpticalFlowEstimate =>
        ShaderResource.Load(typeof(MediaComputeShaders), "MediaOpticalFlowEstimate.wgsl");

    public static string OpticalFlowSmooth =>
        ShaderResource.Load(typeof(MediaComputeShaders), "MediaOpticalFlowSmooth.wgsl");

    public static string OpticalFlowWarp =>
        ShaderResource.Load(typeof(MediaComputeShaders), "MediaOpticalFlowWarp.wgsl");

    public static string VectorOverlayComposite =>
        ShaderResource.Load(typeof(MediaComputeShaders), "MediaVectorOverlayComposite.wgsl");

    public static string CompositeBlend =>
        ShaderResource.Load(typeof(MediaComputeShaders), "MediaCompositeBlend.wgsl");

    public static string SeparableBlur =>
        ShaderResource.Load(typeof(MediaComputeShaders), "MediaSeparableBlur.wgsl");
}

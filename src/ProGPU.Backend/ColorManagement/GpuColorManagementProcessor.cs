using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;

namespace ProGPU.Backend;

/// <summary>
/// Full specification for a GPU color-management, gamut, ICC 3D LUT, tone-mapping,
/// and transfer-function resolve pass executed by <see cref="GpuColorManagementProcessor"/>.
/// </summary>
public readonly record struct ColorManagementResolveRequest(
    ProGpuColorSpace SourceColorSpace,
    ProGpuColorSpace DestinationColorSpace,
    ToneMappingOptions ToneMapping,
    HdrDisplayMetadata DisplayMetadata,
    bool SourceIsPremultiplied = true,
    bool OutputPremultiplied = true,
    IccColorTransform? IccTransform = null,
    bool HardwareSrgbTarget = false,
    bool ClampOutput01 = true,
    int OutputBitDepth = 8,
    Vector4? SourceUvRect = null)
{
    public static ColorManagementResolveRequest Create(
        ProGpuColorSpace sourceColorSpace,
        ProGpuColorSpace destinationColorSpace,
        TextureFormat destinationFormat,
        ToneMappingOptions? toneMapping = null,
        HdrDisplayMetadata? displayMetadata = null,
        bool sourceIsPremultiplied = true,
        bool outputPremultiplied = true,
        IccColorTransform? iccTransform = null,
        Vector4? sourceUvRect = null)
    {
        ArgumentNullException.ThrowIfNull(sourceColorSpace);
        ArgumentNullException.ThrowIfNull(destinationColorSpace);

        bool hardwareSrgb = destinationFormat is TextureFormat.Bgra8UnormSrgb or TextureFormat.Rgba8UnormSrgb;
        bool isFloating = destinationFormat is TextureFormat.Rgba16float or TextureFormat.Rgba32float;
        int bitDepth = destinationFormat switch
        {
            TextureFormat.Rgb10A2Unorm => 10,
            TextureFormat.Rgba16float or TextureFormat.Rgba32float => 16,
            _ => 8
        };

        var meta = (displayMetadata ?? (isFloating ? HdrDisplayMetadata.AppleXdr : HdrDisplayMetadata.Sdr)).Sanitize();
        var tm = (toneMapping ?? ToneMappingOptions.None).Sanitize();
        if (isFloating)
        {
            tm = tm with { EnableDithering = false };
        }

        return new ColorManagementResolveRequest(
            sourceColorSpace,
            destinationColorSpace,
            tm,
            meta,
            sourceIsPremultiplied,
            outputPremultiplied,
            iccTransform,
            hardwareSrgb,
            ClampOutput01: !isFloating,
            OutputBitDepth: bitDepth,
            SourceUvRect: sourceUvRect);
    }
}

/// <summary>
/// GPU-accelerated end-to-end linear color management, ICC 3D LUT transform,
/// wide-gamut matrix/compression, 7-operator shader tone mapping, and HDR PQ/HLG/scRGB/EDR
/// output resolve processor backed by canonical <c>ColorManagementResolve.wgsl</c>.
/// </summary>
public static unsafe class GpuColorManagementProcessor
{
    private const int MaxCached3DLutsPerContext = 16;

    [StructLayout(LayoutKind.Sequential)]
    internal struct ColorResolveUniforms
    {
        public Vector4 Modes;
        public Vector4 Flags0;
        public Vector4 Flags1;
        public Vector4 Grading;
        public Vector4 Luminance0;
        public Vector4 Luminance1;
        public Vector4 GamutRow0;
        public Vector4 GamutRow1;
        public Vector4 GamutRow2;
        public Vector4 LumaWeights;
        public Vector4 SrcPara0;
        public Vector4 SrcPara1;
        public Vector4 DstPara0;
        public Vector4 DstPara1;
        public Vector4 SourceUvRect;
    }

    private static readonly object s_cacheLock = new();
    private static readonly Dictionary<WgpuContext, ResourceCache> s_caches = new();

    static GpuColorManagementProcessor()
    {
        WgpuContext.Disposing += ReleaseCache;
    }

    /// <summary>
    /// Resolves <paramref name="source"/> into <paramref name="destination"/> applying
    /// EOTF, optional ICC 3D LUT, gamut matrix, tone mapping, OETF, and dithering.
    /// </summary>
    public static void Resolve(
        GpuTexture source,
        GpuTexture destination,
        in ColorManagementResolveRequest request,
        Color clearColor = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(GpuTexture));
        }
        if (!ReferenceEquals(source.Context, destination.Context))
        {
            throw new InvalidOperationException("Source and destination textures must belong to the same WgpuContext.");
        }
        if (!destination.Usage.HasFlag(TextureUsage.RenderAttachment))
        {
            throw new InvalidOperationException("Destination texture must include RenderAttachment usage.");
        }

        Resolve(
            source,
            destination.ViewPtr,
            destination.Format,
            in request,
            destinationViewport: null,
            clearColor: clearColor);

        destination.AlphaMode = request.OutputPremultiplied
            ? GpuTextureAlphaMode.Premultiplied
            : GpuTextureAlphaMode.Straight;
        destination.ColorSpace = request.DestinationColorSpace;
        destination.HdrMetadata = request.DisplayMetadata;
        destination.Context.NotifyTextureContentChanged();
    }

    /// <summary>
    /// Resolves <paramref name="source"/> into a WebGPU render-target <paramref name="destinationView"/>
    /// (swapchain backbuffer or offscreen texture view) in a single fullscreen GPU pass.
    /// </summary>
    public static void Resolve(
        GpuTexture source,
        TextureView* destinationView,
        TextureFormat destinationFormat,
        in ColorManagementResolveRequest request,
        GpuTextureBlitViewport? destinationViewport = null,
        Color clearColor = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(GpuTexture));
        }
        if (destinationView == null)
        {
            throw new ArgumentNullException(nameof(destinationView));
        }
        if (!source.Usage.HasFlag(TextureUsage.TextureBinding))
        {
            throw new InvalidOperationException("Color management resolve requires TextureBinding usage on the source texture.");
        }
        if (source.Dimension != GpuTextureDimension.Dimension2D || source.DepthOrArrayLayers != 1 || source.SampleCount != 1)
        {
            throw new NotSupportedException("Color management resolve supports single-sample 2D textures with one layer.");
        }
        destinationViewport?.Validate(nameof(destinationViewport));

        var context = source.Context;
        lock (context.RenderLock)
        {
            context.ThrowIfDeviceLost();

            var cache = GetOrCreateCache(context);
            var resources = cache.GetResources(destinationFormat);
            Sampler* sampler = resources.Sampler;
            BindGroupLayout* bindGroupLayout = resources.BindGroupLayout;
            RenderPipeline* pipeline = resources.Pipeline;
            GpuBuffer uniformBuffer = resources.Uniforms;
            TextureView* activeLutView = resources.FallbackLutView;
            Icc3DLutData? bakedLut = null;
            var effectiveRequest = request;

            // Determine whether ICC transform can run analytically or requires a baked 3D LUT
            var iccTransform = ResolveIccTransform(in request);
            if (iccTransform is not null && !iccTransform.IsIdentity)
            {
                if (!iccTransform.TryGetAnalyticalGpuParameters(out _, out _, out _))
                {
                    bool usePqShaper = request.SourceColorSpace.IsLinear && request.SourceColorSpace.IsExtendedRange;
                    bakedLut = cache.GetOrBake3DLut(iccTransform, usePqShaper, out activeLutView);
                }
            }

            var uniforms = BuildUniforms(in effectiveRequest, iccTransform, bakedLut);
            uniformBuffer.WriteSingle(uniforms);

            var entries = stackalloc BindGroupEntry[4];
            entries[0] = new BindGroupEntry { Binding = 0, Sampler = sampler };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = source.ViewPtr };
            entries[2] = new BindGroupEntry { Binding = 2, Buffer = uniformBuffer.BufferPtr, Offset = 0, Size = (ulong)sizeof(ColorResolveUniforms) };
            entries[3] = new BindGroupEntry { Binding = 3, TextureView = activeLutView };

            var bgDesc = new BindGroupDescriptor
            {
                Layout = bindGroupLayout,
                EntryCount = 4,
                Entries = entries
            };
            var bindGroup = context.Api.DeviceCreateBindGroup(context.Device, &bgDesc);
            if (bindGroup == null)
            {
                throw new InvalidOperationException("Failed to create color management resolve bind group.");
            }

            CommandEncoder* encoder = null;
            CommandBuffer* commandBuffer = null;
            try
            {
                var encoderDesc = new CommandEncoderDescriptor();
                encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &encoderDesc);
                if (encoder == null)
                {
                    throw new InvalidOperationException("Failed to create command encoder for color management resolve.");
                }

                var colorAttachment = new RenderPassColorAttachment
                {
                    View = destinationView,
                    LoadOp = LoadOp.Clear,
                    StoreOp = StoreOp.Store,
                    ClearValue = clearColor
                };
                var passDesc = new RenderPassDescriptor
                {
                    ColorAttachmentCount = 1,
                    ColorAttachments = &colorAttachment
                };
                var pass = context.Api.CommandEncoderBeginRenderPass(encoder, &passDesc);
                if (pass == null)
                {
                    throw new InvalidOperationException("Failed to begin render pass for color management resolve.");
                }
                try
                {
                    if (destinationViewport is { } vp)
                    {
                        context.Api.RenderPassEncoderSetViewport(pass, vp.X, vp.Y, vp.Width, vp.Height, 0f, 1f);
                    }
                    context.Api.RenderPassEncoderSetPipeline(pass, pipeline);
                    context.Api.RenderPassEncoderSetBindGroup(pass, 0, bindGroup, 0, null);
                    context.Api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
                    context.Api.RenderPassEncoderEnd(pass);
                }
                finally
                {
                    context.Api.RenderPassEncoderRelease(pass);
                }

                var finishDesc = new CommandBufferDescriptor();
                commandBuffer = context.Api.CommandEncoderFinish(encoder, &finishDesc);
                if (commandBuffer == null)
                {
                    throw new InvalidOperationException("Failed to finish command buffer for color management resolve.");
                }

                var cmdBufPtr = commandBuffer;
                context.Submit(1, &cmdBufPtr);
            }
            finally
            {
                if (commandBuffer != null) context.Api.CommandBufferRelease(commandBuffer);
                if (encoder != null) context.Api.CommandEncoderRelease(encoder);
                context.Api.BindGroupRelease(bindGroup);
            }
        }
    }

    /// <summary>
    /// Convenience helper that converts a source texture from its color space (or explicit override)
    /// into a destination texture's color space with optional ICC transform and tone mapping.
    /// </summary>
    public static void ConvertColorSpace(
        GpuTexture source,
        GpuTexture destination,
        ProGpuColorSpace? sourceSpaceOverride = null,
        ProGpuColorSpace? destinationSpaceOverride = null,
        IccColorTransform? iccTransform = null,
        ToneMappingOptions? toneMapping = null,
        HdrDisplayMetadata? displayMetadata = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        var srcSpace = sourceSpaceOverride ?? source.ColorSpace;
        var dstSpace = destinationSpaceOverride ?? destination.ColorSpace;
        bool outputPremul = destination.AlphaMode == GpuTextureAlphaMode.Premultiplied;
        var request = ColorManagementResolveRequest.Create(
            srcSpace,
            dstSpace,
            destination.Format,
            toneMapping: toneMapping,
            displayMetadata: displayMetadata ?? source.HdrMetadata,
            sourceIsPremultiplied: source.AlphaMode == GpuTextureAlphaMode.Premultiplied,
            outputPremultiplied: outputPremul,
            iccTransform: iccTransform);

        Resolve(source, destination, in request);
    }

    internal static ColorResolveUniforms BuildUniforms(
        in ColorManagementResolveRequest request,
        IccColorTransform? iccTransform,
        Icc3DLutData? bakedLut)
    {
        var src = request.SourceColorSpace;
        var dst = request.DestinationColorSpace;
        var tm = request.ToneMapping.Sanitize();
        var meta = request.DisplayMetadata.Sanitize();

        ColorTransferParameters srcTransfer = src.Transfer;
        ColorTransferParameters dstTransfer = dst.Transfer;
        ColorMatrix3x3 gamutMatrix = src.GetLinearGamutMatrixTo(dst);

        float lutMode = 0f;
        float lutGrid = 1f;
        float lutShaperMaxPq = 1f;

        if (bakedLut is not null)
        {
            // Baked 3D LUT encapsulates source -> destination ICC transform completely.
            lutMode = bakedLut.UsesPqShaperDomain ? 2f : 1f;
            lutGrid = bakedLut.GridSize;
            float maxNits = Math.Clamp(bakedLut.ShaperMaxLinearValue * HdrDisplayMetadata.DefaultPaperWhiteNits, 100f, 10000f);
            lutShaperMaxPq = ColorTransferParameters.LinearNitsToPq(maxNits);

            if (bakedLut.UsesPqShaperDomain)
            {
                // LUT takes linear input and emits destination-space output (or linear if dst is linear)
                srcTransfer = ColorTransferParameters.Linear;
                gamutMatrix = ColorMatrix3x3.Identity;
                dstTransfer = ColorTransferParameters.Linear;
            }
            else
            {
                // LUT operates directly in [0,1] encoded source -> encoded destination domain
                srcTransfer = ColorTransferParameters.Linear;
                gamutMatrix = ColorMatrix3x3.Identity;
                dstTransfer = ColorTransferParameters.Linear;
            }
        }
        else if (iccTransform is not null &&
                 !iccTransform.IsIdentity &&
                 iccTransform.TryGetAnalyticalGpuParameters(out var analSrc, out var analMat, out var analDst))
        {
            srcTransfer = analSrc;
            gamutMatrix = analMat;
            dstTransfer = analDst;
        }

        // If destination attachment is hardware *UnormSrgb, the GPU applies linear->sRGB automatically on write.
        if (request.HardwareSrgbTarget && dstTransfer.Kind == ColorTransferFunction.Srgb)
        {
            dstTransfer = ColorTransferParameters.Linear;
        }

        // Determine linear output scaling (e.g., Windows scRGB 80-nit reference vs Apple EDR paper-white reference)
        float linearOutScale = 1f;
        if (dstTransfer.IsLinear)
        {
            if (MathF.Abs(dst.ReferenceWhiteNits - HdrDisplayMetadata.WindowsScRgbReferenceWhiteNits) < 1f)
            {
                linearOutScale = meta.PaperWhiteNits / HdrDisplayMetadata.WindowsScRgbReferenceWhiteNits;
            }
            else
            {
                linearOutScale = meta.LinearOutputScale;
            }
        }

        // Also handle source scRGB 80-nit linear input scaling into paper-white normalized working space
        float exposureScale = tm.ExposureScale;
        if (srcTransfer.IsLinear &&
            MathF.Abs(src.ReferenceWhiteNits - HdrDisplayMetadata.WindowsScRgbReferenceWhiteNits) < 1f &&
            MathF.Abs(dst.ReferenceWhiteNits - HdrDisplayMetadata.WindowsScRgbReferenceWhiteNits) >= 1f)
        {
            exposureScale *= HdrDisplayMetadata.WindowsScRgbReferenceWhiteNits / MathF.Max(meta.PaperWhiteNits, 1f);
        }

        float ditherQuantum = request.OutputBitDepth switch
        {
            <= 8 => 1f / 255f,
            10 => 1f / 1023f,
            _ => 0f
        };
        bool doDither = tm.EnableDithering && ditherQuantum > 0f && !request.HardwareSrgbTarget;

        float srcPaperWhite = src.Transfer.Kind is ColorTransferFunction.Pq or ColorTransferFunction.Hlg
            ? MathF.Max(src.Transfer.PaperWhiteNits, 1f)
            : meta.PaperWhiteNits;
        float srcPeak = MathF.Max(tm.SourcePeakLuminanceNits, src.Transfer.PeakLuminanceNits);
        float dstPeak = MathF.Max(tm.DisplayPeakLuminanceNits, meta.MaxLuminanceNits);
        if (tm.Operator != ToneMappingOperator.None)
        {
            dstPeak = tm.DisplayPeakLuminanceNits;
        }

        float srcHlgGamma = ColorTransferParameters.ComputeHlgSystemGamma(src.Transfer.PeakLuminanceNits, src.Transfer.HlgSystemGamma);
        float dstHlgGamma = ColorTransferParameters.ComputeHlgSystemGamma(dstPeak, dst.Transfer.HlgSystemGamma);

        var uvRect = request.SourceUvRect ?? new Vector4(0f, 0f, 1f, 1f);

        return new ColorResolveUniforms
        {
            Modes = new Vector4(
                EncodeTransferId(srcTransfer.Kind),
                EncodeTransferId(dstTransfer.Kind),
                (float)tm.Operator,
                (float)tm.GamutMapping),
            Flags0 = new Vector4(
                request.SourceIsPremultiplied ? 1f : 0f,
                request.OutputPremultiplied ? 1f : 0f,
                lutMode,
                lutGrid),
            Flags1 = new Vector4(
                doDither ? 1f : 0f,
                ditherQuantum,
                request.ClampOutput01 ? 1f : 0f,
                lutShaperMaxPq),
            Grading = new Vector4(
                exposureScale,
                tm.Contrast,
                tm.Saturation,
                tm.WhitePoint),
            Luminance0 = new Vector4(
                srcPaperWhite,
                srcPeak,
                tm.PaperWhiteNits,
                dstPeak),
            Luminance1 = new Vector4(
                tm.MinDisplayLuminanceNits,
                linearOutScale,
                srcHlgGamma,
                dstHlgGamma),
            GamutRow0 = gamutMatrix.Row0,
            GamutRow1 = gamutMatrix.Row1,
            GamutRow2 = gamutMatrix.Row2,
            LumaWeights = new Vector4(dst.LuminanceWeights, 0f),
            SrcPara0 = new Vector4(srcTransfer.G, srcTransfer.A, srcTransfer.B, srcTransfer.C),
            SrcPara1 = new Vector4(srcTransfer.D, srcTransfer.E, srcTransfer.F, 0f),
            DstPara0 = new Vector4(dstTransfer.G, dstTransfer.A, dstTransfer.B, dstTransfer.C),
            DstPara1 = new Vector4(dstTransfer.D, dstTransfer.E, dstTransfer.F, 0f),
            SourceUvRect = uvRect
        };
    }

    private static IccColorTransform? ResolveIccTransform(in ColorManagementResolveRequest request)
    {
        if (request.IccTransform is not null)
        {
            return request.IccTransform;
        }
        if (request.SourceColorSpace.IccProfile is { RequiresLutEvaluation: true } ||
            request.DestinationColorSpace.IccProfile is { RequiresLutEvaluation: true })
        {
            return IccColorTransform.Create(request.SourceColorSpace, request.DestinationColorSpace);
        }
        return null;
    }

    private static float EncodeTransferId(ColorTransferFunction kind) => kind switch
    {
        ColorTransferFunction.Linear => 0f,
        ColorTransferFunction.Srgb => 1f,
        ColorTransferFunction.Bt709 => 2f,
        ColorTransferFunction.Gamma22 => 3f,
        ColorTransferFunction.Gamma24 => 4f,
        ColorTransferFunction.Gamma26 => 5f,
        ColorTransferFunction.Pq => 6f,
        ColorTransferFunction.Hlg => 7f,
        ColorTransferFunction.Parametric => 8f,
        _ => 0f
    };

    private static ResourceCache GetOrCreateCache(WgpuContext context)
    {
        lock (s_cacheLock)
        {
            if (!s_caches.TryGetValue(context, out var cache))
            {
                cache = new ResourceCache(context);
                s_caches[context] = cache;
            }
            return cache;
        }
    }

    private static void ReleaseCache(WgpuContext context)
    {
        ResourceCache? cache;
        lock (s_cacheLock)
        {
            if (!s_caches.Remove(context, out cache))
            {
                return;
            }
        }
        cache.QueueDisposal();
    }

    private sealed class CachedLutEntry
    {
        public required Icc3DLutData Data { get; init; }
        public IntPtr Texture { get; init; }
        public IntPtr View { get; init; }
        public long LastUsedTick { get; set; }
    }

    private sealed class ResourceCache
    {
        private readonly WgpuContext _context;
        private readonly object _lock = new();
        private readonly Dictionary<TextureFormat, IntPtr> _pipelines = new();
        private readonly Dictionary<(ulong Hash, bool PqDomain), CachedLutEntry> _lutCache = new();
        private IntPtr _shader;
        private IntPtr _sampler;
        private IntPtr _bindGroupLayout;
        private IntPtr _pipelineLayout;
        private IntPtr _fallbackLutTexture;
        private IntPtr _fallbackLutView;
        private GpuBuffer? _uniformBuffer;
        private long _usageClock;

        public ResourceCache(WgpuContext context)
        {
            _context = context;
        }

        internal readonly struct ResolveResources(
            Sampler* sampler,
            BindGroupLayout* bindGroupLayout,
            RenderPipeline* pipeline,
            GpuBuffer uniforms,
            TextureView* fallbackLutView)
        {
            public readonly Sampler* Sampler = sampler;
            public readonly BindGroupLayout* BindGroupLayout = bindGroupLayout;
            public readonly RenderPipeline* Pipeline = pipeline;
            public readonly GpuBuffer Uniforms = uniforms;
            public readonly TextureView* FallbackLutView = fallbackLutView;
        }

        public ResolveResources GetResources(TextureFormat destinationFormat)
        {
            lock (_lock)
            {
                EnsureCommonResources();
                if (!_pipelines.TryGetValue(destinationFormat, out var pipeline))
                {
                    pipeline = (IntPtr)CreatePipeline(
                        _context,
                        (ShaderModule*)_shader,
                        (PipelineLayout*)_pipelineLayout,
                        destinationFormat);
                    _pipelines[destinationFormat] = pipeline;
                }

                return new ResolveResources(
                    (Sampler*)_sampler,
                    (BindGroupLayout*)_bindGroupLayout,
                    (RenderPipeline*)pipeline,
                    _uniformBuffer!,
                    (TextureView*)_fallbackLutView);
            }
        }

        public Icc3DLutData GetOrBake3DLut(
            IccColorTransform transform,
            bool usePqShaperDomain,
            out TextureView* lutView)
        {
            lock (_lock)
            {
                EnsureCommonResources();
                var key = (transform.TransformHash, usePqShaperDomain);
                if (_lutCache.TryGetValue(key, out var entry))
                {
                    entry.LastUsedTick = ++_usageClock;
                    lutView = (TextureView*)entry.View;
                    return entry.Data;
                }

                if (_lutCache.Count >= MaxCached3DLutsPerContext)
                {
                    EvictOldestLut();
                }

                var lutData = transform.Bake3DLut(gridSize: 33, usePqShaperDomain: usePqShaperDomain);
                Create3DLutTexture(_context, lutData, out var texPtr, out var viewPtr);
                entry = new CachedLutEntry
                {
                    Data = lutData,
                    Texture = (IntPtr)texPtr,
                    View = (IntPtr)viewPtr,
                    LastUsedTick = ++_usageClock
                };
                _lutCache[key] = entry;
                lutView = viewPtr;
                return lutData;
            }
        }

        private void EvictOldestLut()
        {
            (ulong, bool)? oldestKey = null;
            long oldestTick = long.MaxValue;
            foreach (var kv in _lutCache)
            {
                if (kv.Value.LastUsedTick < oldestTick)
                {
                    oldestTick = kv.Value.LastUsedTick;
                    oldestKey = kv.Key;
                }
            }

            if (oldestKey is { } key && _lutCache.Remove(key, out var evicted))
            {
                if (!_context.IsDisposed)
                {
                    _context.QueueTextureViewDisposal(evicted.View);
                    _context.QueueTextureDisposal(evicted.Texture);
                }
            }
        }

        public void QueueDisposal()
        {
            lock (_lock)
            {
                if (!_context.IsDisposed)
                {
                    foreach (var pipeline in _pipelines.Values)
                    {
                        _context.QueueRenderPipelineDisposal(pipeline);
                    }
                    foreach (var lut in _lutCache.Values)
                    {
                        _context.QueueTextureViewDisposal(lut.View);
                        _context.QueueTextureDisposal(lut.Texture);
                    }
                    _context.QueueTextureViewDisposal(_fallbackLutView);
                    _context.QueueTextureDisposal(_fallbackLutTexture);
                    _context.QueuePipelineLayoutDisposal(_pipelineLayout);
                    _context.QueueBindGroupLayoutDisposal(_bindGroupLayout);
                    _context.QueueSamplerDisposal(_sampler);
                    _context.QueueShaderModuleDisposal(_shader);
                    _uniformBuffer?.Dispose();
                }

                _pipelines.Clear();
                _lutCache.Clear();
                _fallbackLutView = IntPtr.Zero;
                _fallbackLutTexture = IntPtr.Zero;
                _pipelineLayout = IntPtr.Zero;
                _bindGroupLayout = IntPtr.Zero;
                _sampler = IntPtr.Zero;
                _shader = IntPtr.Zero;
                _uniformBuffer = null;
            }
        }

        private void EnsureCommonResources()
        {
            if (_shader != IntPtr.Zero)
            {
                return;
            }

            ShaderModule* shader = null;
            Sampler* sampler = null;
            BindGroupLayout* bgl = null;
            PipelineLayout* pl = null;
            Texture* fallbackTex = null;
            TextureView* fallbackView = null;
            try
            {
                shader = CreateShader(_context);
                sampler = CreateSampler(_context);
                bgl = CreateBindGroupLayout(_context);
                pl = CreatePipelineLayout(_context, bgl);
                _uniformBuffer = new GpuBuffer(
                    _context,
                    (uint)sizeof(ColorResolveUniforms),
                    BufferUsage.Uniform | BufferUsage.CopyDst,
                    "Color Management Resolve Uniforms");

                var identityLut = new Icc3DLutData(1, false, 1f, [1f, 1f, 1f, 1f], 0UL);
                Create3DLutTexture(_context, identityLut, out fallbackTex, out fallbackView);

                _shader = (IntPtr)shader;
                _sampler = (IntPtr)sampler;
                _bindGroupLayout = (IntPtr)bgl;
                _pipelineLayout = (IntPtr)pl;
                _fallbackLutTexture = (IntPtr)fallbackTex;
                _fallbackLutView = (IntPtr)fallbackView;
            }
            catch
            {
                _uniformBuffer?.Dispose();
                _uniformBuffer = null;
                if (fallbackView != null) _context.Api.TextureViewRelease(fallbackView);
                if (fallbackTex != null) _context.Api.TextureRelease(fallbackTex);
                if (pl != null) _context.Api.PipelineLayoutRelease(pl);
                if (bgl != null) _context.Api.BindGroupLayoutRelease(bgl);
                if (sampler != null) _context.Api.SamplerRelease(sampler);
                if (shader != null) _context.Api.ShaderModuleRelease(shader);
                throw;
            }
        }
    }

    private static void Create3DLutTexture(
        WgpuContext context,
        Icc3DLutData lutData,
        out Texture* texture,
        out TextureView* view)
    {
        uint size = (uint)lutData.GridSize;
        var texDesc = new TextureDescriptor
        {
            Usage = TextureUsage.TextureBinding | TextureUsage.CopyDst,
            Dimension = TextureDimension.Dimension3D,
            Size = new Extent3D { Width = size, Height = size, DepthOrArrayLayers = size },
            Format = TextureFormat.Rgba16float,
            MipLevelCount = 1,
            SampleCount = 1
        };
        texture = context.Api.DeviceCreateTexture(context.Device, &texDesc);
        if (texture == null)
        {
            throw new InvalidOperationException("Failed to create 3D ICC LUT texture.");
        }

        byte[] bytes = lutData.ToRgba16FloatBytes();
        uint bytesPerRow = size * 8u; // Rgba16float = 8 bytes per texel
        fixed (byte* dataPtr = bytes)
        {
            var dest = new ImageCopyTexture
            {
                Texture = texture,
                MipLevel = 0,
                Origin = new Origin3D { X = 0, Y = 0, Z = 0 },
                Aspect = TextureAspect.All
            };
            var layout = new TextureDataLayout
            {
                Offset = 0,
                BytesPerRow = bytesPerRow,
                RowsPerImage = size
            };
            var extent = new Extent3D { Width = size, Height = size, DepthOrArrayLayers = size };
            context.Api.QueueWriteTexture(context.Queue, &dest, dataPtr, (nuint)bytes.Length, &layout, &extent);
        }

        var viewDesc = new TextureViewDescriptor
        {
            Format = TextureFormat.Rgba16float,
            Dimension = TextureViewDimension.Dimension3D,
            BaseMipLevel = 0,
            MipLevelCount = 1,
            BaseArrayLayer = 0,
            ArrayLayerCount = 1,
            Aspect = TextureAspect.All
        };
        view = context.Api.TextureCreateView(texture, &viewDesc);
        if (view == null)
        {
            context.Api.TextureRelease(texture);
            texture = null;
            throw new InvalidOperationException("Failed to create 3D ICC LUT texture view.");
        }
    }

    private static ShaderModule* CreateShader(WgpuContext context)
    {
        var sourcePointer = SilkMarshal.StringToPtr(Shaders.ColorManagementResolveShader);
        var labelPointer = SilkMarshal.StringToPtr("ProGPU Color Management Resolve Shader");
        try
        {
            var wgslDescriptor = new ShaderModuleWGSLDescriptor
            {
                Chain = new ChainedStruct { Next = null, SType = SType.ShaderModuleWgslDescriptor },
                Code = (byte*)sourcePointer
            };
            var descriptor = new ShaderModuleDescriptor
            {
                NextInChain = (ChainedStruct*)&wgslDescriptor,
                Label = (byte*)labelPointer
            };
            var shader = context.Api.DeviceCreateShaderModule(context.Device, &descriptor);
            if (shader == null)
            {
                throw new InvalidOperationException("Failed to create color management resolve shader.");
            }
            return shader;
        }
        finally
        {
            SilkMarshal.Free(sourcePointer);
            SilkMarshal.Free(labelPointer);
        }
    }

    private static Sampler* CreateSampler(WgpuContext context)
    {
        var descriptor = new SamplerDescriptor
        {
            AddressModeU = AddressMode.ClampToEdge,
            AddressModeV = AddressMode.ClampToEdge,
            AddressModeW = AddressMode.ClampToEdge,
            MagFilter = FilterMode.Linear,
            MinFilter = FilterMode.Linear,
            MipmapFilter = MipmapFilterMode.Nearest,
            LodMinClamp = 0f,
            LodMaxClamp = 0f,
            MaxAnisotropy = 1
        };
        var sampler = context.Api.DeviceCreateSampler(context.Device, &descriptor);
        if (sampler == null)
        {
            throw new InvalidOperationException("Failed to create color management resolve sampler.");
        }
        return sampler;
    }

    private static BindGroupLayout* CreateBindGroupLayout(WgpuContext context)
    {
        var entries = stackalloc BindGroupLayoutEntry[4];
        entries[0] = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Fragment,
            Sampler = new SamplerBindingLayout { Type = SamplerBindingType.Filtering }
        };
        entries[1] = new BindGroupLayoutEntry
        {
            Binding = 1,
            Visibility = ShaderStage.Fragment,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.Float,
                ViewDimension = TextureViewDimension.Dimension2D,
                Multisampled = false
            }
        };
        entries[2] = new BindGroupLayoutEntry
        {
            Binding = 2,
            Visibility = ShaderStage.Fragment,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                HasDynamicOffset = false,
                MinBindingSize = (ulong)sizeof(ColorResolveUniforms)
            }
        };
        entries[3] = new BindGroupLayoutEntry
        {
            Binding = 3,
            Visibility = ShaderStage.Fragment,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.Float,
                ViewDimension = TextureViewDimension.Dimension3D,
                Multisampled = false
            }
        };
        var descriptor = new BindGroupLayoutDescriptor
        {
            EntryCount = 4,
            Entries = entries
        };
        var bindGroupLayout = context.Api.DeviceCreateBindGroupLayout(context.Device, &descriptor);
        if (bindGroupLayout == null)
        {
            throw new InvalidOperationException("Failed to create color management resolve bind-group layout.");
        }
        return bindGroupLayout;
    }

    private static PipelineLayout* CreatePipelineLayout(WgpuContext context, BindGroupLayout* bindGroupLayout)
    {
        var layouts = stackalloc BindGroupLayout*[1];
        layouts[0] = bindGroupLayout;
        var descriptor = new PipelineLayoutDescriptor
        {
            BindGroupLayoutCount = 1,
            BindGroupLayouts = layouts
        };
        var pipelineLayout = context.Api.DeviceCreatePipelineLayout(context.Device, &descriptor);
        if (pipelineLayout == null)
        {
            throw new InvalidOperationException("Failed to create color management resolve pipeline layout.");
        }
        return pipelineLayout;
    }

    private static RenderPipeline* CreatePipeline(
        WgpuContext context,
        ShaderModule* shader,
        PipelineLayout* pipelineLayout,
        TextureFormat format)
    {
        var vertexEntryPointer = SilkMarshal.StringToPtr("vs_main");
        var fragmentEntryPointer = SilkMarshal.StringToPtr("fs_main");
        var labelPointer = SilkMarshal.StringToPtr("ProGPU Color Management Resolve Pipeline");
        try
        {
            var vertexState = new VertexState
            {
                Module = shader,
                EntryPoint = (byte*)vertexEntryPointer
            };
            var colorTarget = new ColorTargetState
            {
                Format = format,
                Blend = null,
                WriteMask = ColorWriteMask.All
            };
            var fragmentState = new FragmentState
            {
                Module = shader,
                EntryPoint = (byte*)fragmentEntryPointer,
                TargetCount = 1,
                Targets = &colorTarget
            };
            var descriptor = new RenderPipelineDescriptor
            {
                Label = (byte*)labelPointer,
                Layout = pipelineLayout,
                Vertex = vertexState,
                Primitive = new PrimitiveState
                {
                    Topology = PrimitiveTopology.TriangleList,
                    StripIndexFormat = IndexFormat.Undefined,
                    FrontFace = FrontFace.Ccw,
                    CullMode = CullMode.None
                },
                Multisample = new MultisampleState
                {
                    Count = 1,
                    Mask = uint.MaxValue,
                    AlphaToCoverageEnabled = false
                },
                Fragment = &fragmentState
            };
            var pipeline = context.Api.DeviceCreateRenderPipeline(context.Device, &descriptor);
            if (pipeline == null)
            {
                throw new InvalidOperationException($"Failed to create color management resolve pipeline for {format}.");
            }
            return pipeline;
        }
        finally
        {
            SilkMarshal.Free(vertexEntryPointer);
            SilkMarshal.Free(fragmentEntryPointer);
            SilkMarshal.Free(labelPointer);
        }
    }
}

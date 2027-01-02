using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Vector;
using Silk.NET.WebGPU;

namespace ProGPU.Media.Editing;

/// <summary>
/// Retained WebGPU compute renderer for <see cref="MediaVectorOverlayNode"/>.
/// Directly shares <see cref="ProGPU.Vector.PathAtlas"/>, <see cref="PathGeometry"/>,
/// <see cref="StrokePathGeometry"/>, <see cref="Brush"/>, and <see cref="Pen"/> to
/// rasterize keyframed vector motion graphics on the GPU and composite them onto
/// video frames without CPU pixel readback.
/// </summary>
public sealed unsafe class MediaVectorOverlayGpuRenderer : IDisposable
{
    private const uint UniformByteSize = 176;
    private const uint WorkgroupSize = 16;
    private const int InitialStopCapacity = 64;

    [StructLayout(LayoutKind.Explicit, Size = 176)]
    private struct VectorOverlayUniforms
    {
        [FieldOffset(0)] public Vector4 InvRow0;
        [FieldOffset(16)] public Vector4 InvRow1;
        [FieldOffset(32)] public Vector4 PathRect;
        [FieldOffset(48)] public Vector4 AtlasOrigin;
        [FieldOffset(64)] public Vector4 TintColor;
        [FieldOffset(80)] public Vector4 GradGeom0;
        [FieldOffset(96)] public Vector4 GradGeom1;
        [FieldOffset(112)] public Vector4 GradTransformRow0;
        [FieldOffset(128)] public Vector4 GradTransformRow1;
        [FieldOffset(144)] public uint BrushType;
        [FieldOffset(148)] public uint SpreadMethod;
        [FieldOffset(152)] public uint StopCount;
        [FieldOffset(156)] public uint BlendMode;
        [FieldOffset(160)] public uint StopOffset;
        [FieldOffset(164)] public uint ColorInterpolationMode;
        [FieldOffset(168)] public uint Reserved0;
        [FieldOffset(172)] public uint Reserved1;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct GradientStopGpu
    {
        [FieldOffset(0)] public Vector4 Color;
        [FieldOffset(16)] public float Offset;
        [FieldOffset(20)] public float Pad0;
        [FieldOffset(24)] public float Pad1;
        [FieldOffset(28)] public float Pad2;
    }

    private readonly struct PreparedDraw
    {
        public PreparedDraw(
            PathAtlas.PathInfo pathInfo,
            Brush brush,
            Matrix3x2 frameToLocal,
            float rasterScaleX,
            float rasterScaleY,
            float opacity,
            Vector4 tint,
            MediaComputeBlendMode blendMode)
        {
            PathInfo = pathInfo;
            Brush = brush;
            FrameToLocal = frameToLocal;
            RasterScaleX = rasterScaleX;
            RasterScaleY = rasterScaleY;
            Opacity = opacity;
            Tint = tint;
            BlendMode = blendMode;
        }

        public PathAtlas.PathInfo PathInfo { get; }
        public Brush Brush { get; }
        public Matrix3x2 FrameToLocal { get; }
        public float RasterScaleX { get; }
        public float RasterScaleY { get; }
        public float Opacity { get; }
        public Vector4 Tint { get; }
        public MediaComputeBlendMode BlendMode { get; }
    }

    private readonly WgpuContext _context;
    private readonly PathAtlas _pathAtlas;
    private readonly bool _ownsPathAtlas;
    private readonly RenderPipelineCache _pipelineCache;
    private readonly WgpuBindGroupLayoutLease _bglLease;
    private readonly WgpuPipelineLayoutLease _plLease;
    private readonly ComputePipeline* _pipeline;
    private readonly GpuBuffer _uniformBuffer;
    private GpuBuffer _stopsBuffer;
    private int _stopsCapacity;
    private GpuTexture? _pingPongTexture;
    private bool _disposed;

    public MediaVectorOverlayGpuRenderer(
        WgpuContext context,
        PathAtlas? sharedPathAtlas = null,
        uint atlasSize = 2048)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            _ownsPathAtlas = sharedPathAtlas is null;
            _pathAtlas = sharedPathAtlas ?? new PathAtlas(_context, atlasSize);
            _pipelineCache = new RenderPipelineCache(_context);
            _bglLease = CreateBindGroupLayout(_context);
            _plLease = CreatePipelineLayout(_context, _bglLease.Handle);
            ShaderModule* shader = _pipelineCache.GetOrCreateShader(
                "ProGPU.Media.Editing.VectorOverlayComposite",
                MediaComputeShaders.VectorOverlayComposite,
                "MediaVectorOverlayCompositeShader");
            _pipeline = _pipelineCache.GetOrCreateComputePipeline(
                "ProGPU.Media.Editing.VectorOverlay.Main",
                shader,
                "cs_main",
                _plLease.Handle);
            _uniformBuffer = new GpuBuffer(
                _context,
                UniformByteSize,
                BufferUsage.Uniform | BufferUsage.CopyDst,
                "Media Vector Overlay Uniforms");
            _stopsCapacity = InitialStopCapacity;
            _stopsBuffer = new GpuBuffer(
                _context,
                checked((uint)(_stopsCapacity * Marshal.SizeOf<GradientStopGpu>())),
                BufferUsage.Storage | BufferUsage.CopyDst,
                "Media Vector Overlay Gradient Stops");
            Span<GradientStopGpu> defaultStop = stackalloc GradientStopGpu[1];
            defaultStop[0] = new GradientStopGpu { Color = Vector4.One, Offset = 0f };
            _stopsBuffer.Write<GradientStopGpu>(defaultStop);
        }
    }

    public PathAtlas PathAtlas => _pathAtlas;

    public int LastRenderedDrawCount { get; private set; }

    /// <summary>
    /// Renders all active <see cref="KeyframedVectorOverlayElement"/>s of
    /// <paramref name="node"/> at <paramref name="timelinePosition"/> onto
    /// <paramref name="input"/> and writes the composited result to <paramref name="output"/>.
    /// Returns the number of GPU vector overlay draws executed (0 means caller can copy input).
    /// </summary>
    public int Render(
        GpuTexture input,
        GpuTexture output,
        MediaVectorOverlayNode node,
        TimeSpan timelinePosition,
        MediaCompositeGpuExecutor? copyHelper = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(node);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateTextures(input, output);

        // Collect active elements in deterministic (ZOrder, index) order
        var activeElements = new List<(KeyframedVectorOverlayElement Element, VectorOverlayFrameState State, int Order)>();
        for (int index = 0; index < node.Elements.Count; index++)
        {
            KeyframedVectorOverlayElement element = node.Elements[index];
            VectorOverlayFrameState state = element.EvaluateAt(timelinePosition, output.Width, output.Height);
            if (!state.IsActive)
            {
                continue;
            }
            if (element.FillBrush is null && (element.StrokePen is null || state.StrokeThickness <= 0f))
            {
                continue;
            }
            activeElements.Add((element, state, index));
        }

        if (activeElements.Count == 0)
        {
            LastRenderedDrawCount = 0;
            if (copyHelper is not null)
            {
                copyHelper.Copy(input, output);
            }
            else
            {
                output.CopyFrom(input);
            }
            return 0;
        }

        activeElements.Sort(static (a, b) =>
        {
            int z = a.Element.ZOrder.CompareTo(b.Element.ZOrder);
            return z != 0 ? z : a.Order.CompareTo(b.Order);
        });

        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            var draws = new List<PreparedDraw>(activeElements.Count * 2);
            for (int index = 0; index < activeElements.Count; index++)
            {
                (KeyframedVectorOverlayElement element, VectorOverlayFrameState state, _) = activeElements[index];
                Matrix3x2 localToFrame = KeyframedVectorOverlayElement.ComputeLocalToFrameTransform(state);
                if (!Matrix3x2.Invert(localToFrame, out Matrix3x2 frameToLocal))
                {
                    continue;
                }

                float scaleX = Math.Clamp(new Vector2(localToFrame.M11, localToFrame.M12).Length(), 0.25f, 8f);
                float scaleY = Math.Clamp(new Vector2(localToFrame.M21, localToFrame.M22).Length(), 0.25f, 8f);

                PathGeometry activeGeometry = state.TrimStart > 0f || state.TrimEnd < 1f
                    ? VectorGeometryUtilities.TrimPathByArcLength(element.Geometry, state.TrimStart, state.TrimEnd)
                    : element.Geometry;

                if (element.FillBrush is { } fillBrush)
                {
                    PathAtlas.PathInfo fillInfo = _pathAtlas.GetOrCreatePath(activeGeometry, scaleX, scaleY);
                    if (fillInfo.Width > 0 && fillInfo.Height > 0)
                    {
                        draws.Add(new PreparedDraw(
                            fillInfo,
                            fillBrush,
                            frameToLocal,
                            scaleX,
                            scaleY,
                            state.Opacity,
                            state.FillTint,
                            element.BlendMode));
                    }
                }

                if (element.StrokePen is { } basePen && state.StrokeThickness > 0f)
                {
                    Pen effectivePen = MathF.Abs(state.StrokeThickness - basePen.Thickness) > 1e-4f
                        ? new Pen(
                            basePen.Brush,
                            state.StrokeThickness,
                            basePen.LineJoin,
                            basePen.MiterLimit,
                            basePen.StartLineCap,
                            basePen.EndLineCap,
                            basePen.DashCap,
                            basePen.DashArray,
                            basePen.DashOffset,
                            basePen.StrokeTransformMode)
                        {
                            ClipMiterAtLimit = basePen.ClipMiterAtLimit,
                            UseWpfJoinSemantics = basePen.UseWpfJoinSemantics
                        }
                        : basePen;

                    PathGeometry flattened = VectorGeometryUtilities.FlattenToLines(activeGeometry);
                    if (StrokePathGeometry.TryCreateWidenedPath(flattened, effectivePen, out PathGeometry widenedStroke))
                    {
                        PathAtlas.PathInfo strokeInfo = _pathAtlas.GetOrCreatePath(widenedStroke, scaleX, scaleY);
                        if (strokeInfo.Width > 0 && strokeInfo.Height > 0)
                        {
                            draws.Add(new PreparedDraw(
                                strokeInfo,
                                effectivePen.Brush,
                                frameToLocal,
                                scaleX,
                                scaleY,
                                state.Opacity,
                                state.FillTint,
                                element.BlendMode));
                        }
                    }
                }
            }

            if (draws.Count == 0)
            {
                LastRenderedDrawCount = 0;
                if (copyHelper is not null)
                {
                    copyHelper.Copy(input, output);
                }
                else
                {
                    output.CopyFrom(input);
                }
                return 0;
            }

            // Batch-rasterize all cold paths via shared ProGPU.Vector.PathAtlas compute pipeline
            _pathAtlas.RasterizePendingPaths();

            // Upload all gradient stops once into storage buffer
            var gpuStops = new List<GradientStopGpu>();
            var stopRanges = new (uint Offset, uint Count)[draws.Count];
            for (int i = 0; i < draws.Count; i++)
            {
                GradientStop[]? brushStops = draws[i].Brush switch
                {
                    LinearGradientBrush linear => linear.Stops,
                    RadialGradientBrush radial => radial.Stops,
                    _ => null
                };
                if (brushStops is { Length: > 0 })
                {
                    uint offset = (uint)gpuStops.Count;
                    var sorted = (GradientStop[])brushStops.Clone();
                    Array.Sort(sorted, static (a, b) => a.Offset.CompareTo(b.Offset));
                    for (int s = 0; s < sorted.Length; s++)
                    {
                        gpuStops.Add(new GradientStopGpu
                        {
                            Color = sorted[s].Color,
                            Offset = sorted[s].Offset
                        });
                    }
                    stopRanges[i] = (offset, (uint)sorted.Length);
                }
                else
                {
                    stopRanges[i] = (0u, 0u);
                }
            }

            if (gpuStops.Count > 0)
            {
                EnsureStopsCapacity(gpuStops.Count);
                _stopsBuffer.Write<GradientStopGpu>(CollectionsMarshal.AsSpan(gpuStops));
            }

            if (draws.Count > 1)
            {
                EnsurePingPongTexture(output.Width, output.Height);
            }

            // Execute each overlay draw with strict parity alternation so source != target
            // for every draw count (even or odd) and the final draw lands directly in `output`.
            GpuTexture currentSource = input;
            for (int i = 0; i < draws.Count; i++)
            {
                int remainingAfterThis = draws.Count - 1 - i;
                GpuTexture currentTarget = (remainingAfterThis & 1) == 0
                    ? output
                    : _pingPongTexture!;

                DispatchSingleDraw(
                    currentSource,
                    currentTarget,
                    draws[i],
                    stopRanges[i].Offset,
                    stopRanges[i].Count);
                currentSource = currentTarget;
            }

            _pathAtlas.CleanupFrame();
            LastRenderedDrawCount = draws.Count;
            return draws.Count;
        }
    }

    private void DispatchSingleDraw(
        GpuTexture source,
        GpuTexture destination,
        in PreparedDraw draw,
        uint stopOffset,
        uint stopCount)
    {
        uint brushType = 0u;
        uint spreadMethod = 0u;
        uint colorInterpolation = 0u;
        Vector4 tintColor = draw.Tint;
        Vector4 gradGeom0 = Vector4.Zero;
        float effectiveOpacity = Math.Clamp(draw.Opacity * Math.Clamp(draw.Brush.Opacity, 0f, 1f), 0f, 1f);
        Vector4 gradGeom1 = new(1f, 1f, effectiveOpacity, 0f);
        Matrix4x4 gradTransform = Matrix4x4.Identity;

        switch (draw.Brush)
        {
            case SolidColorBrush solid:
                brushType = 0u;
                tintColor = solid.Color * draw.Tint;
                break;

            case LinearGradientBrush linear:
                brushType = 1u;
                spreadMethod = (uint)linear.SpreadMethod;
                colorInterpolation = (uint)linear.ColorInterpolationMode;
                gradGeom0 = new Vector4(linear.StartPoint.X, linear.StartPoint.Y, linear.EndPoint.X, linear.EndPoint.Y);
                gradTransform = linear.CoordinateTransform;
                break;

            case RadialGradientBrush radial:
                brushType = 2u;
                spreadMethod = (uint)radial.SpreadMethod;
                colorInterpolation = (uint)radial.ColorInterpolationMode;
                gradGeom0 = new Vector4(radial.Center.X, radial.Center.Y, radial.GradientOrigin.X, radial.GradientOrigin.Y);
                gradGeom1 = new Vector4(radial.RadiusX, radial.RadiusY, effectiveOpacity, 0f);
                gradTransform = radial.CoordinateTransform;
                break;

            default:
                brushType = 0u;
                tintColor = draw.Tint;
                break;
        }

        // Matrix3x2 in System.Numerics uses row-vector multiplication:
        //   localX = px * M11 + py * M21 + M31
        //   localY = px * M12 + py * M22 + M32
        Matrix3x2 inv = draw.FrameToLocal;
        PathAtlas.PathInfo info = draw.PathInfo;
        var uniforms = new VectorOverlayUniforms
        {
            InvRow0 = new Vector4(inv.M11, inv.M21, inv.M31, draw.RasterScaleX),
            InvRow1 = new Vector4(inv.M12, inv.M22, inv.M32, draw.RasterScaleY),
            PathRect = new Vector4(info.MinX, info.MinY, info.Width, info.Height),
            AtlasOrigin = new Vector4(info.X, info.Y, info.Key.SubpixelX, info.Key.SubpixelY),
            TintColor = tintColor,
            GradGeom0 = gradGeom0,
            GradGeom1 = gradGeom1,
            GradTransformRow0 = new Vector4(gradTransform.M11, gradTransform.M21, gradTransform.M41, 0f),
            GradTransformRow1 = new Vector4(gradTransform.M12, gradTransform.M22, gradTransform.M42, 0f),
            BrushType = brushType,
            SpreadMethod = spreadMethod,
            StopCount = stopCount,
            BlendMode = (uint)draw.BlendMode,
            StopOffset = stopOffset,
            ColorInterpolationMode = colorInterpolation
        };

        Span<VectorOverlayUniforms> uniformSpan = stackalloc VectorOverlayUniforms[1];
        uniformSpan[0] = uniforms;
        _uniformBuffer.Write<VectorOverlayUniforms>(uniformSpan);

        IWebGpuApi wgpu = _context.Api;
        BindGroup* bindGroup = null;
        CommandEncoder* encoder = null;
        ComputePassEncoder* pass = null;
        CommandBuffer* commandBuffer = null;

        try
        {
            var entries = stackalloc BindGroupEntry[5];
            entries[0] = new BindGroupEntry { Binding = 0, TextureView = source.ViewPtr };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = destination.ViewPtr };
            entries[2] = new BindGroupEntry { Binding = 2, TextureView = _pathAtlas.AtlasTexture.ViewPtr };
            entries[3] = new BindGroupEntry { Binding = 3, Buffer = _uniformBuffer.BufferPtr, Offset = 0, Size = UniformByteSize };
            entries[4] = new BindGroupEntry { Binding = 4, Buffer = _stopsBuffer.BufferPtr, Offset = 0, Size = _stopsBuffer.Size };

            var bgDesc = new BindGroupDescriptor
            {
                Layout = _bglLease.Handle,
                EntryCount = 5,
                Entries = entries
            };
            bindGroup = wgpu.DeviceCreateBindGroup(_context.Device, &bgDesc);
            if (bindGroup == null)
            {
                throw new InvalidOperationException("Failed to create bind group for vector overlay composite pass.");
            }

            var encDesc = new CommandEncoderDescriptor();
            encoder = wgpu.DeviceCreateCommandEncoder(_context.Device, &encDesc);
            var passDesc = new ComputePassDescriptor();
            pass = wgpu.CommandEncoderBeginComputePass(encoder, &passDesc);
            wgpu.ComputePassEncoderSetPipeline(pass, _pipeline);
            wgpu.ComputePassEncoderSetBindGroup(pass, 0, bindGroup, 0, null);
            wgpu.ComputePassEncoderDispatchWorkgroups(
                pass,
                (destination.Width + WorkgroupSize - 1) / WorkgroupSize,
                (destination.Height + WorkgroupSize - 1) / WorkgroupSize,
                1);
            wgpu.ComputePassEncoderEnd(pass);
            wgpu.ComputePassEncoderRelease(pass);
            pass = null;

            var cbDesc = new CommandBufferDescriptor();
            commandBuffer = wgpu.CommandEncoderFinish(encoder, &cbDesc);
            _context.Submit(1, &commandBuffer);
        }
        finally
        {
            if (pass != null) wgpu.ComputePassEncoderRelease(pass);
            if (commandBuffer != null) wgpu.CommandBufferRelease(commandBuffer);
            if (encoder != null) wgpu.CommandEncoderRelease(encoder);
            if (bindGroup != null) wgpu.BindGroupRelease(bindGroup);
        }
    }

    private void EnsurePingPongTexture(uint width, uint height)
    {
        if (_pingPongTexture is not null &&
            !_pingPongTexture.IsDisposed &&
            _pingPongTexture.Width == width &&
            _pingPongTexture.Height == height)
        {
            return;
        }
        _pingPongTexture?.Dispose();
        _pingPongTexture = new GpuTexture(
            _context,
            width,
            height,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.StorageBinding | TextureUsage.CopySrc | TextureUsage.CopyDst,
            "Media Vector Overlay PingPong");
    }

    private void EnsureStopsCapacity(int requiredStops)
    {
        if (requiredStops <= _stopsCapacity)
        {
            return;
        }
        int nextCapacity = Math.Max(requiredStops, _stopsCapacity * 2);
        _stopsBuffer.Dispose();
        _stopsCapacity = nextCapacity;
        _stopsBuffer = new GpuBuffer(
            _context,
            checked((uint)(_stopsCapacity * Marshal.SizeOf<GradientStopGpu>())),
            BufferUsage.Storage | BufferUsage.CopyDst,
            "Media Vector Overlay Gradient Stops");
    }

    private void ValidateTextures(GpuTexture input, GpuTexture output)
    {
        ObjectDisposedException.ThrowIf(input.IsDisposed, input);
        ObjectDisposedException.ThrowIf(output.IsDisposed, output);
        if (!ReferenceEquals(input.Context, _context) || !ReferenceEquals(output.Context, _context))
        {
            throw new ArgumentException("Vector overlay textures must belong to the renderer's WebGPU context.");
        }
        if (ReferenceEquals(input, output))
        {
            throw new ArgumentException("Vector overlay input and output textures must be distinct.");
        }
        if (!input.Usage.HasFlag(TextureUsage.TextureBinding))
        {
            throw new ArgumentException("Vector overlay input requires TextureBinding usage.");
        }
        if (!output.Usage.HasFlag(TextureUsage.StorageBinding) || output.Format != TextureFormat.Rgba8Unorm)
        {
            throw new ArgumentException("Vector overlay output requires Rgba8Unorm with StorageBinding usage.");
        }
        if (input.Width != output.Width || input.Height != output.Height)
        {
            throw new ArgumentException("Vector overlay input and output dimensions must match.");
        }
    }

    private static WgpuBindGroupLayoutLease CreateBindGroupLayout(WgpuContext context)
    {
        var entries = stackalloc BindGroupLayoutEntry[5];
        entries[0] = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Compute,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.Float,
                ViewDimension = TextureViewDimension.Dimension2D
            }
        };
        entries[1] = new BindGroupLayoutEntry
        {
            Binding = 1,
            Visibility = ShaderStage.Compute,
            StorageTexture = new StorageTextureBindingLayout
            {
                Access = StorageTextureAccess.WriteOnly,
                Format = TextureFormat.Rgba8Unorm,
                ViewDimension = TextureViewDimension.Dimension2D
            }
        };
        entries[2] = new BindGroupLayoutEntry
        {
            Binding = 2,
            Visibility = ShaderStage.Compute,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.Float,
                ViewDimension = TextureViewDimension.Dimension2D
            }
        };
        entries[3] = new BindGroupLayoutEntry
        {
            Binding = 3,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                MinBindingSize = UniformByteSize
            }
        };
        entries[4] = new BindGroupLayoutEntry
        {
            Binding = 4,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.ReadOnlyStorage,
                MinBindingSize = 32
            }
        };
        var desc = new BindGroupLayoutDescriptor { EntryCount = 5, Entries = entries };
        return context.AcquireSharedBindGroupLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", "VectorOverlayCompositeBgl"),
            &desc);
    }

    private static WgpuPipelineLayoutLease CreatePipelineLayout(WgpuContext context, BindGroupLayout* bgl)
    {
        var layouts = stackalloc BindGroupLayout*[1] { bgl };
        var desc = new PipelineLayoutDescriptor { BindGroupLayoutCount = 1, BindGroupLayouts = layouts };
        return context.AcquireSharedPipelineLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", "VectorOverlayCompositePl"),
            &desc);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _pingPongTexture?.Dispose();
        _pingPongTexture = null;
        _uniformBuffer.Dispose();
        _stopsBuffer.Dispose();
        if (_ownsPathAtlas)
        {
            _pathAtlas.Dispose();
        }
        _pipelineCache.Dispose();
        _plLease.Dispose();
        _bglLease.Dispose();
    }
}

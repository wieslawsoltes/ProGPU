using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using Silk.NET.WebGPU;

namespace ProGPU.Media.Editing;

/// <summary>
/// Retained WebGPU compute executor for multi-layer compositing, solid-color
/// generation, scaled frame copies, and separable Gaussian/Box blur nodes.
/// </summary>
public sealed unsafe class MediaCompositeGpuExecutor : IDisposable
{
    private const uint WorkgroupSize = 16;

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct CompositeUniforms
    {
        [FieldOffset(0)] public Vector4 DestRect;
        [FieldOffset(16)] public Vector4 SolidColor;
        [FieldOffset(32)] public float Opacity;
        [FieldOffset(36)] public float UseMask;
        [FieldOffset(40)] public float Pad0;
        [FieldOffset(44)] public float Pad1;
        [FieldOffset(48)] public uint BlendMode;
        [FieldOffset(52)] public uint Reserved0;
        [FieldOffset(56)] public uint Reserved1;
        [FieldOffset(60)] public uint Reserved2;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct BlurUniforms
    {
        [FieldOffset(0)] public float Sigma;
        [FieldOffset(4)] public uint Radius;
        [FieldOffset(8)] public uint KernelType;
        [FieldOffset(12)] public uint Axis;
    }

    private readonly WgpuContext _context;
    private readonly RenderPipelineCache _pipelineCache;
    private readonly WgpuBindGroupLayoutLease _compositeBgl;
    private readonly WgpuPipelineLayoutLease _compositePl;
    private readonly WgpuBindGroupLayoutLease _blurBgl;
    private readonly WgpuPipelineLayoutLease _blurPl;
    private readonly ComputePipeline* _solidColorPipeline;
    private readonly ComputePipeline* _copyPipeline;
    private readonly ComputePipeline* _compositePipeline;
    private readonly ComputePipeline* _blurPipeline;
    private readonly GpuBuffer _compositeUniform;
    private readonly GpuBuffer _blurUniformH;
    private readonly GpuBuffer _blurUniformV;
    private readonly GpuTexture _dummy1x1;
    private GpuTexture? _blurIntermediate;
    private bool _disposed;

    public MediaCompositeGpuExecutor(WgpuContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            _pipelineCache = new RenderPipelineCache(_context);
            _compositeBgl = CreateCompositeBgl(_context);
            _compositePl = CreatePipelineLayout(_context, "MediaCompositePl", _compositeBgl.Handle);
            ShaderModule* compShader = _pipelineCache.GetOrCreateShader(
                "ProGPU.Media.Editing.CompositeBlend",
                MediaComputeShaders.CompositeBlend,
                "MediaCompositeBlendShader");
            _solidColorPipeline = _pipelineCache.GetOrCreateComputePipeline(
                "ProGPU.Media.Editing.Composite.SolidColor",
                compShader,
                "cs_solid_color",
                _compositePl.Handle);
            _copyPipeline = _pipelineCache.GetOrCreateComputePipeline(
                "ProGPU.Media.Editing.Composite.Copy",
                compShader,
                "cs_copy",
                _compositePl.Handle);
            _compositePipeline = _pipelineCache.GetOrCreateComputePipeline(
                "ProGPU.Media.Editing.Composite.Blend",
                compShader,
                "cs_composite",
                _compositePl.Handle);

            _blurBgl = CreateBlurBgl(_context);
            _blurPl = CreatePipelineLayout(_context, "MediaBlurPl", _blurBgl.Handle);
            ShaderModule* blurShader = _pipelineCache.GetOrCreateShader(
                "ProGPU.Media.Editing.SeparableBlur",
                MediaComputeShaders.SeparableBlur,
                "MediaSeparableBlurShader");
            _blurPipeline = _pipelineCache.GetOrCreateComputePipeline(
                "ProGPU.Media.Editing.Blur.Main",
                blurShader,
                "cs_main",
                _blurPl.Handle);

            _compositeUniform = new GpuBuffer(
                _context,
                64,
                BufferUsage.Uniform | BufferUsage.CopyDst,
                "Media Composite Uniforms");
            _blurUniformH = new GpuBuffer(
                _context,
                16,
                BufferUsage.Uniform | BufferUsage.CopyDst,
                "Media Blur Horizontal Uniform");
            _blurUniformV = new GpuBuffer(
                _context,
                16,
                BufferUsage.Uniform | BufferUsage.CopyDst,
                "Media Blur Vertical Uniform");

            _dummy1x1 = new GpuTexture(
                _context,
                1,
                1,
                TextureFormat.Rgba8Unorm,
                TextureUsage.TextureBinding | TextureUsage.CopyDst,
                "Media Composite Dummy 1x1");
            byte[] white = [255, 255, 255, 255];
            _dummy1x1.WritePixels<byte>(white);
        }
    }

    public void FillSolidColor(GpuTexture output, uint argbColor)
    {
        Vector4 color = UnpackArgb(argbColor);
        FillSolidColor(output, color);
    }

    public void FillSolidColor(GpuTexture output, Vector4 straightRgba)
    {
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateStorageTarget(output);

        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            Span<CompositeUniforms> uniforms = stackalloc CompositeUniforms[1];
            uniforms[0] = new CompositeUniforms
            {
                DestRect = new Vector4(0f, 0f, 1f, 1f),
                SolidColor = Vector4.Clamp(straightRgba, Vector4.Zero, Vector4.One),
                Opacity = 1f,
                UseMask = 0f,
                BlendMode = 0u
            };
            _compositeUniform.Write<CompositeUniforms>(uniforms);
            DispatchComposite(_solidColorPipeline, _dummy1x1, _dummy1x1, _dummy1x1, output);
        }
    }

    public void Copy(GpuTexture source, GpuTexture output)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateStorageTarget(output);
        if (ReferenceEquals(source, output))
        {
            return;
        }

        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            Span<CompositeUniforms> uniforms = stackalloc CompositeUniforms[1];
            uniforms[0] = new CompositeUniforms
            {
                DestRect = new Vector4(0f, 0f, 1f, 1f),
                SolidColor = Vector4.One,
                Opacity = 1f,
                UseMask = 0f,
                BlendMode = 0u
            };
            _compositeUniform.Write<CompositeUniforms>(uniforms);
            DispatchComposite(_copyPipeline, source, _dummy1x1, _dummy1x1, output);
        }
    }

    public void Composite(
        GpuTexture background,
        GpuTexture foreground,
        GpuTexture? mask,
        GpuTexture output,
        Vector4 normalizedDestRect,
        float opacity,
        MediaComputeBlendMode blendMode)
    {
        ArgumentNullException.ThrowIfNull(background);
        ArgumentNullException.ThrowIfNull(foreground);
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateStorageTarget(output);
        if (ReferenceEquals(background, output) || ReferenceEquals(foreground, output))
        {
            throw new ArgumentException("Composite inputs and output textures must be distinct.");
        }

        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            Span<CompositeUniforms> uniforms = stackalloc CompositeUniforms[1];
            uniforms[0] = new CompositeUniforms
            {
                DestRect = normalizedDestRect,
                SolidColor = Vector4.Zero,
                Opacity = Math.Clamp(opacity, 0f, 1f),
                UseMask = mask is not null ? 1f : 0f,
                BlendMode = (uint)blendMode
            };
            _compositeUniform.Write<CompositeUniforms>(uniforms);
            DispatchComposite(_compositePipeline, background, foreground, mask ?? _dummy1x1, output);
        }
    }

    public void Blur(
        GpuTexture source,
        GpuTexture output,
        float sigmaOrRadius,
        MediaBlurKernelType kernelType)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateStorageTarget(output);

        float clamped = float.IsFinite(sigmaOrRadius) ? Math.Clamp(sigmaOrRadius, 0f, 32f) : 0f;
        uint radius = kernelType == MediaBlurKernelType.Box
            ? (uint)Math.Clamp((int)MathF.Floor(clamped), 0, 96)
            : (uint)Math.Clamp((int)MathF.Ceiling(clamped * 3f), 0, 96);
        if (radius == 0u)
        {
            Copy(source, output);
            return;
        }

        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            EnsureBlurIntermediate(output.Width, output.Height);
            Span<BlurUniforms> uH = stackalloc BlurUniforms[1];
            uH[0] = new BlurUniforms { Sigma = clamped, Radius = radius, KernelType = (uint)kernelType, Axis = 0u };
            _blurUniformH.Write<BlurUniforms>(uH);

            Span<BlurUniforms> uV = stackalloc BlurUniforms[1];
            uV[0] = new BlurUniforms { Sigma = clamped, Radius = radius, KernelType = (uint)kernelType, Axis = 1u };
            _blurUniformV.Write<BlurUniforms>(uV);

            IWebGpuApi wgpu = _context.Api;
            BindGroup* bgH = null;
            BindGroup* bgV = null;
            CommandEncoder* encoder = null;
            CommandBuffer* cb = null;
            try
            {
                bgH = CreateBlurBindGroup(source, _blurIntermediate!, _blurUniformH);
                bgV = CreateBlurBindGroup(_blurIntermediate!, output, _blurUniformV);

                var encDesc = new CommandEncoderDescriptor();
                encoder = wgpu.DeviceCreateCommandEncoder(_context.Device, &encDesc);
                uint wgX = (output.Width + WorkgroupSize - 1) / WorkgroupSize;
                uint wgY = (output.Height + WorkgroupSize - 1) / WorkgroupSize;

                var passDesc = new ComputePassDescriptor();
                ComputePassEncoder* passH = wgpu.CommandEncoderBeginComputePass(encoder, &passDesc);
                try
                {
                    wgpu.ComputePassEncoderSetPipeline(passH, _blurPipeline);
                    wgpu.ComputePassEncoderSetBindGroup(passH, 0, bgH, 0, null);
                    wgpu.ComputePassEncoderDispatchWorkgroups(passH, wgX, wgY, 1);
                    wgpu.ComputePassEncoderEnd(passH);
                }
                finally
                {
                    wgpu.ComputePassEncoderRelease(passH);
                }

                ComputePassEncoder* passV = wgpu.CommandEncoderBeginComputePass(encoder, &passDesc);
                try
                {
                    wgpu.ComputePassEncoderSetPipeline(passV, _blurPipeline);
                    wgpu.ComputePassEncoderSetBindGroup(passV, 0, bgV, 0, null);
                    wgpu.ComputePassEncoderDispatchWorkgroups(passV, wgX, wgY, 1);
                    wgpu.ComputePassEncoderEnd(passV);
                }
                finally
                {
                    wgpu.ComputePassEncoderRelease(passV);
                }

                var cbDesc = new CommandBufferDescriptor();
                cb = wgpu.CommandEncoderFinish(encoder, &cbDesc);
                _context.Submit(1, &cb);
            }
            finally
            {
                if (cb != null) wgpu.CommandBufferRelease(cb);
                if (encoder != null) wgpu.CommandEncoderRelease(encoder);
                if (bgH != null) wgpu.BindGroupRelease(bgH);
                if (bgV != null) wgpu.BindGroupRelease(bgV);
            }
        }
    }

    private BindGroup* CreateBlurBindGroup(GpuTexture input, GpuTexture output, GpuBuffer uniform)
    {
        var entries = stackalloc BindGroupEntry[3];
        entries[0] = new BindGroupEntry { Binding = 0, TextureView = input.ViewPtr };
        entries[1] = new BindGroupEntry { Binding = 1, TextureView = output.ViewPtr };
        entries[2] = new BindGroupEntry { Binding = 2, Buffer = uniform.BufferPtr, Offset = 0, Size = 16 };
        var bgDesc = new BindGroupDescriptor { Layout = _blurBgl.Handle, EntryCount = 3, Entries = entries };
        BindGroup* bg = _context.Api.DeviceCreateBindGroup(_context.Device, &bgDesc);
        if (bg == null)
        {
            throw new InvalidOperationException("Failed to create MediaBlur bind group.");
        }
        return bg;
    }

    private void DispatchComposite(
        ComputePipeline* pipeline,
        GpuTexture bg,
        GpuTexture fg,
        GpuTexture mask,
        GpuTexture output)
    {
        IWebGpuApi wgpu = _context.Api;
        BindGroup* bindGroup = null;
        CommandEncoder* encoder = null;
        ComputePassEncoder* pass = null;
        CommandBuffer* cb = null;
        try
        {
            var entries = stackalloc BindGroupEntry[5];
            entries[0] = new BindGroupEntry { Binding = 0, TextureView = bg.ViewPtr };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = fg.ViewPtr };
            entries[2] = new BindGroupEntry { Binding = 2, TextureView = mask.ViewPtr };
            entries[3] = new BindGroupEntry { Binding = 3, TextureView = output.ViewPtr };
            entries[4] = new BindGroupEntry { Binding = 4, Buffer = _compositeUniform.BufferPtr, Offset = 0, Size = 64 };
            var bgDesc = new BindGroupDescriptor
            {
                Layout = _compositeBgl.Handle,
                EntryCount = 5,
                Entries = entries
            };
            bindGroup = wgpu.DeviceCreateBindGroup(_context.Device, &bgDesc);
            if (bindGroup == null)
            {
                throw new InvalidOperationException("Failed to create MediaComposite bind group.");
            }

            var encDesc = new CommandEncoderDescriptor();
            encoder = wgpu.DeviceCreateCommandEncoder(_context.Device, &encDesc);
            var passDesc = new ComputePassDescriptor();
            pass = wgpu.CommandEncoderBeginComputePass(encoder, &passDesc);
            wgpu.ComputePassEncoderSetPipeline(pass, pipeline);
            wgpu.ComputePassEncoderSetBindGroup(pass, 0, bindGroup, 0, null);
            wgpu.ComputePassEncoderDispatchWorkgroups(
                pass,
                (output.Width + WorkgroupSize - 1) / WorkgroupSize,
                (output.Height + WorkgroupSize - 1) / WorkgroupSize,
                1);
            wgpu.ComputePassEncoderEnd(pass);
            wgpu.ComputePassEncoderRelease(pass);
            pass = null;

            var cbDesc = new CommandBufferDescriptor();
            cb = wgpu.CommandEncoderFinish(encoder, &cbDesc);
            _context.Submit(1, &cb);
        }
        finally
        {
            if (pass != null) wgpu.ComputePassEncoderRelease(pass);
            if (cb != null) wgpu.CommandBufferRelease(cb);
            if (encoder != null) wgpu.CommandEncoderRelease(encoder);
            if (bindGroup != null) wgpu.BindGroupRelease(bindGroup);
        }
    }

    private void EnsureBlurIntermediate(uint width, uint height)
    {
        if (_blurIntermediate is not null &&
            !_blurIntermediate.IsDisposed &&
            _blurIntermediate.Width == width &&
            _blurIntermediate.Height == height)
        {
            return;
        }
        _blurIntermediate?.Dispose();
        _blurIntermediate = new GpuTexture(
            _context,
            width,
            height,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.StorageBinding,
            "Media Separable Blur Intermediate");
    }

    private void ValidateStorageTarget(GpuTexture output)
    {
        ObjectDisposedException.ThrowIf(output.IsDisposed, output);
        if (!ReferenceEquals(output.Context, _context))
        {
            throw new ArgumentException("Output texture must belong to the executor's WebGPU context.");
        }
        if (!output.Usage.HasFlag(TextureUsage.StorageBinding) || output.Format != TextureFormat.Rgba8Unorm)
        {
            throw new ArgumentException("Compute output texture requires Rgba8Unorm with StorageBinding usage.");
        }
    }

    private static Vector4 UnpackArgb(uint argb)
    {
        const float inv = 1f / 255f;
        return new Vector4(
            ((argb >> 16) & 0xff) * inv,
            ((argb >> 8) & 0xff) * inv,
            (argb & 0xff) * inv,
            ((argb >> 24) & 0xff) * inv);
    }

    private static WgpuBindGroupLayoutLease CreateCompositeBgl(WgpuContext context)
    {
        var entries = stackalloc BindGroupLayoutEntry[5];
        for (uint i = 0; i < 3; i++)
        {
            entries[i] = new BindGroupLayoutEntry
            {
                Binding = i,
                Visibility = ShaderStage.Compute,
                Texture = new TextureBindingLayout
                {
                    SampleType = TextureSampleType.Float,
                    ViewDimension = TextureViewDimension.Dimension2D
                }
            };
        }
        entries[3] = new BindGroupLayoutEntry
        {
            Binding = 3,
            Visibility = ShaderStage.Compute,
            StorageTexture = new StorageTextureBindingLayout
            {
                Access = StorageTextureAccess.WriteOnly,
                Format = TextureFormat.Rgba8Unorm,
                ViewDimension = TextureViewDimension.Dimension2D
            }
        };
        entries[4] = new BindGroupLayoutEntry
        {
            Binding = 4,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                MinBindingSize = 64
            }
        };
        var desc = new BindGroupLayoutDescriptor { EntryCount = 5, Entries = entries };
        return context.AcquireSharedBindGroupLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", "MediaCompositeBgl"),
            &desc);
    }

    private static WgpuBindGroupLayoutLease CreateBlurBgl(WgpuContext context)
    {
        var entries = stackalloc BindGroupLayoutEntry[3];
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
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                MinBindingSize = 16
            }
        };
        var desc = new BindGroupLayoutDescriptor { EntryCount = 3, Entries = entries };
        return context.AcquireSharedBindGroupLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", "MediaBlurBgl"),
            &desc);
    }

    private static WgpuPipelineLayoutLease CreatePipelineLayout(WgpuContext context, string key, BindGroupLayout* bgl)
    {
        var layouts = stackalloc BindGroupLayout*[1] { bgl };
        var desc = new PipelineLayoutDescriptor { BindGroupLayoutCount = 1, BindGroupLayouts = layouts };
        return context.AcquireSharedPipelineLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", key),
            &desc);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _blurIntermediate?.Dispose();
        _blurIntermediate = null;
        _dummy1x1.Dispose();
        _compositeUniform.Dispose();
        _blurUniformH.Dispose();
        _blurUniformV.Dispose();
        _pipelineCache.Dispose();
        _compositePl.Dispose();
        _compositeBgl.Dispose();
        _blurPl.Dispose();
        _blurBgl.Dispose();
    }
}

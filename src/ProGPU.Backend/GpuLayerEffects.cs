using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;

namespace ProGPU.Backend;

/// <summary>
/// Selects one of the six canonical split GPU layer-effect programs shared verbatim
/// across C++ (<c>progpu_native_layer_effects.cpp</c>), Rust (<c>NativeLayerEffects</c>),
/// and C# (<see cref="Shaders.NativeLayerEffectColorMatrixShader"/> et al.).
/// </summary>
public enum GpuLayerEffectKind : uint
{
    ColorMatrix = 0,
    Convolution = 1,
    Composite = 2,
    Lighting = 3,
    FactorMultiply = 4,
    MaterialNoise = 5
}

/// <summary>
/// Pure-C# WebGPU executor for the 6 canonical split <c>NativeLayerEffect*.wgsl</c>
/// fullscreen render-pass shaders. Pipelines are compiled lazily on first use and
/// share a single 88-vec4 (1408-byte) uniform + 2-texture bind-group layout per device.
/// </summary>
public sealed unsafe class GpuLayerEffects : IDisposable
{
    public const int UniformVectorCount = 88;
    public const uint UniformBlockSizeBytes = UniformVectorCount * 16u;

    private readonly WgpuContext _context;
    private readonly RenderPipelineCache _pipelineCache;
    private readonly GpuBuffer _uniformBuffer;
    private readonly WgpuBindGroupLayoutLease _bindGroupLayoutLease;
    private readonly WgpuPipelineLayoutLease _pipelineLayoutLease;
    private readonly BindGroupLayout* _bindGroupLayout;
    private readonly PipelineLayout* _pipelineLayout;
    private bool _disposed;

    public GpuLayerEffects(WgpuContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _pipelineCache = new RenderPipelineCache(context);
        _uniformBuffer = new GpuBuffer(
            context,
            UniformBlockSizeBytes,
            BufferUsage.Uniform | BufferUsage.CopyDst,
            "GpuLayerEffects Uniform Block");

        var entries = stackalloc BindGroupLayoutEntry[3];
        entries[0] = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Fragment,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                HasDynamicOffset = false,
                MinBindingSize = UniformBlockSizeBytes
            }
        };
        entries[1] = new BindGroupLayoutEntry
        {
            Binding = 1,
            Visibility = ShaderStage.Fragment,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.UnfilterableFloat,
                ViewDimension = TextureViewDimension.Dimension2D,
                Multisampled = false
            }
        };
        entries[2] = new BindGroupLayoutEntry
        {
            Binding = 2,
            Visibility = ShaderStage.Fragment,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.UnfilterableFloat,
                ViewDimension = TextureViewDimension.Dimension2D,
                Multisampled = false
            }
        };

        var bglDesc = new BindGroupLayoutDescriptor
        {
            EntryCount = 3,
            Entries = entries
        };
        _bindGroupLayoutLease = context.AcquireSharedBindGroupLayout(
            new WgpuDeviceResourceKey("ProGPU.Backend.GpuLayerEffects", "LayerEffectBindings"),
            &bglDesc);
        _bindGroupLayout = _bindGroupLayoutLease.Handle;

        var layouts = stackalloc BindGroupLayout*[1] { _bindGroupLayout };
        var plDesc = new PipelineLayoutDescriptor
        {
            BindGroupLayoutCount = 1,
            BindGroupLayouts = layouts
        };
        _pipelineLayoutLease = context.AcquireSharedPipelineLayout(
            new WgpuDeviceResourceKey("ProGPU.Backend.GpuLayerEffects", "LayerEffectPipeline"),
            &plDesc);
        _pipelineLayout = _pipelineLayoutLease.Handle;
    }

    public WgpuContext Context => _context;

    /// <summary>
    /// Executes one canonical split layer-effect shader immediately into <paramref name="destination"/>
    /// using the supplied 88-<see cref="Vector4"/> uniform block (exact ABI match with
    /// <c>NativeLayerEffectCommon.wgsl</c>).
    /// </summary>
    public void Apply(
        GpuLayerEffectKind kind,
        ReadOnlySpan<Vector4> uniformBlock,
        GpuTexture firstInput,
        GpuTexture? secondInput,
        GpuTexture destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(firstInput);
        ArgumentNullException.ThrowIfNull(destination);
        if (uniformBlock.Length is <= 0 or > UniformVectorCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(uniformBlock),
                $"Uniform block must contain between 1 and {UniformVectorCount} Vector4 entries.");
        }

        Span<Vector4> padded = stackalloc Vector4[UniformVectorCount];
        uniformBlock.CopyTo(padded);

        lock (_context.RenderLock)
        {
            _uniformBuffer.Write(padded);

            var second = secondInput ?? firstInput;
            var pipeline = EnsurePipeline(kind, destination.Format);

            var bgEntries = stackalloc BindGroupEntry[3];
            bgEntries[0] = new BindGroupEntry
            {
                Binding = 0,
                Buffer = _uniformBuffer.BufferPtr,
                Offset = 0,
                Size = UniformBlockSizeBytes
            };
            bgEntries[1] = new BindGroupEntry
            {
                Binding = 1,
                TextureView = firstInput.ViewPtr
            };
            bgEntries[2] = new BindGroupEntry
            {
                Binding = 2,
                TextureView = second.ViewPtr
            };

            var bgDesc = new BindGroupDescriptor
            {
                Layout = _bindGroupLayout,
                EntryCount = 3,
                Entries = bgEntries
            };
            var bindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &bgDesc);
            if (bindGroup == null)
            {
                throw new InvalidOperationException($"Failed to create bind group for layer effect '{kind}'.");
            }

            CommandEncoder* encoder = null;
            CommandBuffer* cmdBuf = null;
            try
            {
                var encDesc = new CommandEncoderDescriptor
                {
                    Label = (byte*)SilkMarshal.StringToPtr("GpuLayerEffects Encoder")
                };
                encoder = _context.Api.DeviceCreateCommandEncoder(_context.Device, &encDesc);
                SilkMarshal.Free((nint)encDesc.Label);

                var colorAttachment = new RenderPassColorAttachment
                {
                    View = destination.ViewPtr,
                    ResolveTarget = null,
                    LoadOp = LoadOp.Clear,
                    StoreOp = StoreOp.Store,
                    ClearValue = new Color { R = 0.0, G = 0.0, B = 0.0, A = 0.0 }
                };
                var passDesc = new RenderPassDescriptor
                {
                    ColorAttachmentCount = 1,
                    ColorAttachments = &colorAttachment,
                    DepthStencilAttachment = null
                };
                var pass = _context.Api.CommandEncoderBeginRenderPass(encoder, &passDesc);
                _context.Api.RenderPassEncoderSetPipeline(pass, pipeline);
                _context.Api.RenderPassEncoderSetBindGroup(pass, 0, bindGroup, 0, null);
                _context.Api.RenderPassEncoderDraw(pass, 3u, 1u, 0u, 0u);
                _context.Api.RenderPassEncoderEnd(pass);
                _context.Api.RenderPassEncoderRelease(pass);

                var cmdDesc = new CommandBufferDescriptor();
                cmdBuf = _context.Api.CommandEncoderFinish(encoder, &cmdDesc);
                _context.Submit(1, &cmdBuf);
            }
            finally
            {
                if (cmdBuf != null) _context.Api.CommandBufferRelease(cmdBuf);
                if (encoder != null) _context.Api.CommandEncoderRelease(encoder);
                _context.Api.BindGroupRelease(bindGroup);
            }
        }
    }

    /// <summary>
    /// Applies a 5x4 affine color matrix (4 column vectors + 1 offset vector) to
    /// <paramref name="source"/> and writes premultiplied RGBA to <paramref name="destination"/>.
    /// </summary>
    public void ApplyColorMatrix(
        GpuTexture source,
        GpuTexture destination,
        Vector4 rowR,
        Vector4 rowG,
        Vector4 rowB,
        Vector4 rowA,
        Vector4 offset,
        bool premultipliedInput = false)
    {
        Span<Vector4> block = stackalloc Vector4[6];
        block[0] = new Vector4(destination.Width, destination.Height, premultipliedInput ? 1f : 0f, 0f);
        block[1] = rowR;
        block[2] = rowG;
        block[3] = rowB;
        block[4] = rowA;
        block[5] = offset;
        Apply(GpuLayerEffectKind.ColorMatrix, block, source, null, destination);
    }

    /// <summary>
    /// Modulates <paramref name="source"/> RGB by bilinearly sampled RGB from <paramref name="factorTexture"/>
    /// scaled by <paramref name="scale"/> using an affine pixel-to-unit-UV transform.
    /// </summary>
    public void ApplyFactorMultiply(
        GpuTexture source,
        GpuTexture factorTexture,
        GpuTexture destination,
        float scale = 1f)
    {
        Span<Vector4> block = stackalloc Vector4[3];
        block[0] = new Vector4(destination.Width, destination.Height, scale, 0f);
        block[1] = new Vector4(1f / Math.Max(1u, destination.Width), 0f, 0f, 0f);
        block[2] = new Vector4(0f, 1f / Math.Max(1u, destination.Height), 0f, 0f);
        Apply(GpuLayerEffectKind.FactorMultiply, block, source, factorTexture, destination);
    }

    private RenderPipeline* EnsurePipeline(GpuLayerEffectKind kind, TextureFormat targetFormat)
    {
        (string shaderKey, string wgsl, string fragmentEntry) = kind switch
        {
            GpuLayerEffectKind.ColorMatrix => ("NativeLayerEffect.ColorMatrix", Shaders.NativeLayerEffectColorMatrixShader, "fs_color_matrix"),
            GpuLayerEffectKind.Convolution => ("NativeLayerEffect.Convolution", Shaders.NativeLayerEffectConvolutionShader, "fs_convolution"),
            GpuLayerEffectKind.Composite => ("NativeLayerEffect.Composite", Shaders.NativeLayerEffectCompositeShader, "fs_composite"),
            GpuLayerEffectKind.Lighting => ("NativeLayerEffect.Lighting", Shaders.NativeLayerEffectLightingShader, "fs_lighting"),
            GpuLayerEffectKind.FactorMultiply => ("NativeLayerEffect.FactorMultiply", Shaders.NativeLayerEffectFactorMultiplyShader, "fs_factor_multiply"),
            GpuLayerEffectKind.MaterialNoise => ("NativeLayerEffect.MaterialNoise", Shaders.NativeLayerEffectMaterialNoiseShader, "fs_material_noise"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        var module = _pipelineCache.GetOrCreateShader(shaderKey, wgsl, shaderKey);
        return _pipelineCache.GetOrCreateRenderPipeline(
            $"{shaderKey}.{targetFormat}",
            module,
            ReadOnlySpan<VertexBufferLayout>.Empty,
            "vs_layer_effect",
            fragmentEntry,
            targetFormat,
            PrimitiveTopology.TriangleList,
            enableBlend: false,
            enableDepthStencil: false,
            sampleCount: 1,
            pipelineLayout: _pipelineLayout);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pipelineCache.Dispose();
        _pipelineLayoutLease.Dispose();
        _bindGroupLayoutLease.Dispose();
        _uniformBuffer.Dispose();
    }
}

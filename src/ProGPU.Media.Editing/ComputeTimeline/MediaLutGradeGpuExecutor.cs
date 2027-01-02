using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Media.Effects;
using Silk.NET.WebGPU;

namespace ProGPU.Media.Editing;

/// <summary>
/// Retained WebGPU compute executor for real-time primary color grading and
/// 3D LUT grading (trilinear and 6-simplex tetrahedral interpolation).
/// </summary>
/// <remarks>
/// Uploaded 3D LUTs are cached as RGBA16F 3D GPU textures keyed by
/// <see cref="ColorLut3D.ContentHash"/> with a bounded LRU capacity, so
/// frame-by-frame timeline playback performs zero LUT uploads after warmup.
/// </remarks>
public sealed unsafe class MediaLutGradeGpuExecutor : IDisposable
{
    private const int MaxCachedLuts = 16;
    private const uint UniformByteSize = 144;
    private const uint WorkgroupSize = 16;

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct LutGradeUniforms
    {
        [FieldOffset(0)] public Vector4 AffineRed;
        [FieldOffset(16)] public Vector4 AffineGreen;
        [FieldOffset(32)] public Vector4 AffineBlue;
        [FieldOffset(48)] public Vector4 LiftAndExposure;
        [FieldOffset(64)] public Vector4 GammaAndTemp;
        [FieldOffset(80)] public Vector4 GainAndTint;
        [FieldOffset(96)] public Vector4 DomainMinAndIntensity;
        [FieldOffset(112)] public Vector4 DomainMaxAndSize;
        [FieldOffset(128)] public uint LutEnabled;
        [FieldOffset(132)] public uint InterpolationMode;
        [FieldOffset(136)] public uint ColorSpaceMode;
        [FieldOffset(140)] public uint LutSize;
    }

    private readonly WgpuContext _context;
    private readonly RenderPipelineCache _pipelineCache;
    private readonly WgpuBindGroupLayoutLease _bindGroupLayoutLease;
    private readonly WgpuPipelineLayoutLease _pipelineLayoutLease;
    private readonly ComputePipeline* _pipeline;
    private readonly GpuBuffer _uniformBuffer;
    private readonly GpuTexture _fallbackIdentityLut;
    private readonly Dictionary<ulong, (GpuTexture Texture, LinkedListNode<ulong> Node)> _lutCache = new();
    private readonly LinkedList<ulong> _lutLru = new();
    private bool _disposed;

    public MediaLutGradeGpuExecutor(WgpuContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            _pipelineCache = new RenderPipelineCache(_context);
            _bindGroupLayoutLease = CreateBindGroupLayout(_context);
            _pipelineLayoutLease = CreatePipelineLayout(_context, _bindGroupLayoutLease.Handle);
            ShaderModule* shader = _pipelineCache.GetOrCreateShader(
                "ProGPU.Media.Editing.LutGrade",
                MediaComputeShaders.LutGrade,
                "MediaLutGradeShader");
            _pipeline = _pipelineCache.GetOrCreateComputePipeline(
                "ProGPU.Media.Editing.LutGrade.Main",
                shader,
                "cs_main",
                _pipelineLayoutLease.Handle);
            _uniformBuffer = new GpuBuffer(
                _context,
                UniformByteSize,
                BufferUsage.Uniform | BufferUsage.CopyDst,
                "Media LUT Grade Uniforms");
            _fallbackIdentityLut = UploadLutTexture(ColorLut3D.CreateIdentity(2, "FallbackIdentity"));
        }
    }

    public int CachedLutCount => _lutCache.Count;

    public void Execute(
        GpuTexture input,
        GpuTexture output,
        MediaColorGradeNode node,
        TimeSpan timelinePosition)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(node);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateTextures(input, output);

        MediaVideoColorTransform affine = node.EvaluateAffineTransform(timelinePosition);
        float exposureStops = Math.Clamp(node.ExposureStopsTrack.Evaluate(timelinePosition), -12f, 12f);
        float exposureMultiplier = MathF.Pow(2f, exposureStops);
        float temperature = Math.Clamp(node.TemperatureTrack.Evaluate(timelinePosition), -1f, 1f);
        float tint = Math.Clamp(node.TintTrack.Evaluate(timelinePosition), -1f, 1f);
        Vector3 lift = node.LiftTrack.Evaluate(timelinePosition);
        Vector3 gammaRaw = node.GammaTrack.Evaluate(timelinePosition);
        Vector3 invGamma = new(
            1f / Math.Clamp(gammaRaw.X, 0.05f, 10f),
            1f / Math.Clamp(gammaRaw.Y, 0.05f, 10f),
            1f / Math.Clamp(gammaRaw.Z, 0.05f, 10f));
        Vector3 gain = Vector3.Max(node.GainTrack.Evaluate(timelinePosition), Vector3.Zero);
        float lutIntensity = Math.Clamp(node.LutIntensityTrack.Evaluate(timelinePosition), 0f, 1f);

        ColorLut3D? lut = node.Lut;
        var uniforms = new LutGradeUniforms
        {
            AffineRed = affine.Red,
            AffineGreen = affine.Green,
            AffineBlue = affine.Blue,
            LiftAndExposure = new Vector4(lift, exposureMultiplier),
            GammaAndTemp = new Vector4(invGamma, temperature),
            GainAndTint = new Vector4(gain, tint),
            DomainMinAndIntensity = new Vector4(lut?.DomainMin ?? Vector3.Zero, lutIntensity),
            DomainMaxAndSize = new Vector4(lut?.DomainMax ?? Vector3.One, lut?.Size ?? 2),
            LutEnabled = lut is not null && lutIntensity > 0f ? 1u : 0u,
            InterpolationMode = (uint)node.InterpolationMode,
            ColorSpaceMode = (uint)node.ColorSpaceMode,
            LutSize = (uint)(lut?.Size ?? 2)
        };

        lock (_context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);

            GpuTexture lutTexture = lut is not null
                ? GetOrUploadLutTexture(lut)
                : _fallbackIdentityLut;

            Span<LutGradeUniforms> uniformSpan = stackalloc LutGradeUniforms[1];
            uniformSpan[0] = uniforms;
            _uniformBuffer.Write<LutGradeUniforms>(uniformSpan);

            DispatchCore(input, output, lutTexture);
        }
    }

    public void ExecuteLut(
        GpuTexture input,
        GpuTexture output,
        ColorLut3D lut,
        float intensity = 1f,
        ColorLutInterpolationMode interpolationMode = ColorLutInterpolationMode.Tetrahedral,
        ColorLutColorSpaceMode colorSpaceMode = ColorLutColorSpaceMode.Direct)
    {
        ArgumentNullException.ThrowIfNull(lut);
        var node = new MediaColorGradeNode("lut-direct")
        {
            Lut = lut,
            InterpolationMode = interpolationMode,
            ColorSpaceMode = colorSpaceMode
        };
        node.LutIntensityTrack.DefaultValue = Math.Clamp(intensity, 0f, 1f);
        Execute(input, output, node, TimeSpan.Zero);
    }

    private void DispatchCore(GpuTexture input, GpuTexture output, GpuTexture lutTexture)
    {
        IWebGpuApi wgpu = _context.Api;
        BindGroup* bindGroup = null;
        CommandEncoder* encoder = null;
        ComputePassEncoder* pass = null;
        CommandBuffer* commandBuffer = null;

        try
        {
            var entries = stackalloc BindGroupEntry[4];
            entries[0] = new BindGroupEntry { Binding = 0, TextureView = input.ViewPtr };
            entries[1] = new BindGroupEntry { Binding = 1, TextureView = output.ViewPtr };
            entries[2] = new BindGroupEntry { Binding = 2, TextureView = lutTexture.ViewPtr };
            entries[3] = new BindGroupEntry
            {
                Binding = 3,
                Buffer = _uniformBuffer.BufferPtr,
                Offset = 0,
                Size = UniformByteSize
            };

            var bgDesc = new BindGroupDescriptor
            {
                Layout = _bindGroupLayoutLease.Handle,
                EntryCount = 4,
                Entries = entries
            };
            bindGroup = wgpu.DeviceCreateBindGroup(_context.Device, &bgDesc);
            if (bindGroup == null)
            {
                throw new InvalidOperationException("Failed to create bind group for MediaLutGrade compute pass.");
            }

            var encDesc = new CommandEncoderDescriptor();
            encoder = wgpu.DeviceCreateCommandEncoder(_context.Device, &encDesc);
            if (encoder == null)
            {
                throw new InvalidOperationException("Failed to create command encoder for MediaLutGrade compute pass.");
            }

            var passDesc = new ComputePassDescriptor();
            pass = wgpu.CommandEncoderBeginComputePass(encoder, &passDesc);
            if (pass == null)
            {
                throw new InvalidOperationException("Failed to begin MediaLutGrade compute pass.");
            }

            wgpu.ComputePassEncoderSetPipeline(pass, _pipeline);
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
            commandBuffer = wgpu.CommandEncoderFinish(encoder, &cbDesc);
            if (commandBuffer == null)
            {
                throw new InvalidOperationException("Failed to finish MediaLutGrade command buffer.");
            }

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

    private GpuTexture GetOrUploadLutTexture(ColorLut3D lut)
    {
        if (_lutCache.TryGetValue(lut.ContentHash, out var cached))
        {
            if (!cached.Texture.IsDisposed && cached.Texture.Width == (uint)lut.Size)
            {
                if (!ReferenceEquals(cached.Node, _lutLru.Last))
                {
                    _lutLru.Remove(cached.Node);
                    _lutLru.AddLast(cached.Node);
                }
                return cached.Texture;
            }

            _lutLru.Remove(cached.Node);
            _lutCache.Remove(lut.ContentHash);
            cached.Texture.Dispose();
        }

        while (_lutCache.Count >= MaxCachedLuts && _lutLru.First is { } oldest)
        {
            ulong evictHash = oldest.Value;
            _lutLru.RemoveFirst();
            if (_lutCache.Remove(evictHash, out var evicted))
            {
                evicted.Texture.Dispose();
            }
        }

        GpuTexture uploaded = UploadLutTexture(lut);
        LinkedListNode<ulong> node = _lutLru.AddLast(lut.ContentHash);
        _lutCache[lut.ContentHash] = (uploaded, node);
        return uploaded;
    }

    private GpuTexture UploadLutTexture(ColorLut3D lut)
    {
        uint dim = checked((uint)lut.Size);
        var texture = new GpuTexture(
            _context,
            width: dim,
            height: dim,
            format: TextureFormat.Rgba16float,
            usage: TextureUsage.TextureBinding | TextureUsage.CopyDst,
            label: string.IsNullOrWhiteSpace(lut.Title) ? $"ColorLut3D_{dim}" : $"ColorLut3D_{lut.Title}",
            sampleCount: 1,
            alphaMode: GpuTextureAlphaMode.Straight,
            depthOrArrayLayers: dim,
            mipLevelCount: 1,
            dimension: GpuTextureDimension.Dimension3D);
        try
        {
            ushort[] texels = lut.ToRgba16FloatTexels();
            texture.WritePixelsVolume<ushort>(texels, 0, 0, 0, dim, dim, dim);
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    private void ValidateTextures(GpuTexture input, GpuTexture output)
    {
        ObjectDisposedException.ThrowIf(input.IsDisposed, input);
        ObjectDisposedException.ThrowIf(output.IsDisposed, output);
        if (!ReferenceEquals(input.Context, _context) || !ReferenceEquals(output.Context, _context))
        {
            throw new ArgumentException("LUT grading textures must belong to the executor's WebGPU context.");
        }
        if (ReferenceEquals(input, output))
        {
            throw new ArgumentException("LUT grading input and output textures must be distinct.");
        }
        if (!input.Usage.HasFlag(TextureUsage.TextureBinding))
        {
            throw new ArgumentException("LUT grading input requires TextureBinding usage.", nameof(input));
        }
        if (!output.Usage.HasFlag(TextureUsage.StorageBinding) || output.Format != TextureFormat.Rgba8Unorm)
        {
            throw new ArgumentException("LUT grading output requires Rgba8Unorm with StorageBinding usage.", nameof(output));
        }
        if (input.Width != output.Width || input.Height != output.Height)
        {
            throw new ArgumentException("LUT grading input and output dimensions must match.");
        }
    }

    private static WgpuBindGroupLayoutLease CreateBindGroupLayout(WgpuContext context)
    {
        var entries = stackalloc BindGroupLayoutEntry[4];
        entries[0] = new BindGroupLayoutEntry
        {
            Binding = 0,
            Visibility = ShaderStage.Compute,
            Texture = new TextureBindingLayout
            {
                SampleType = TextureSampleType.Float,
                ViewDimension = TextureViewDimension.Dimension2D,
                Multisampled = false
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
                ViewDimension = TextureViewDimension.Dimension3D,
                Multisampled = false
            }
        };
        entries[3] = new BindGroupLayoutEntry
        {
            Binding = 3,
            Visibility = ShaderStage.Compute,
            Buffer = new BufferBindingLayout
            {
                Type = BufferBindingType.Uniform,
                HasDynamicOffset = false,
                MinBindingSize = UniformByteSize
            }
        };

        var desc = new BindGroupLayoutDescriptor
        {
            EntryCount = 4,
            Entries = entries
        };
        return context.AcquireSharedBindGroupLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", "LutGradeBindGroupLayout"),
            &desc);
    }

    private static WgpuPipelineLayoutLease CreatePipelineLayout(
        WgpuContext context,
        BindGroupLayout* bindGroupLayout)
    {
        var layouts = stackalloc BindGroupLayout*[1] { bindGroupLayout };
        var desc = new PipelineLayoutDescriptor
        {
            BindGroupLayoutCount = 1,
            BindGroupLayouts = layouts
        };
        return context.AcquireSharedPipelineLayout(
            new WgpuDeviceResourceKey("ProGPU.Media.Editing", "LutGradePipelineLayout"),
            &desc);
    }

    internal bool ContainsCachedLut(ulong contentHash)
    {
        lock (_context.RenderLock)
        {
            return _lutCache.ContainsKey(contentHash);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        foreach ((GpuTexture texture, _) in _lutCache.Values)
        {
            texture.Dispose();
        }
        _lutCache.Clear();
        _lutLru.Clear();
        _fallbackIdentityLut.Dispose();
        _uniformBuffer.Dispose();
        _pipelineCache.Dispose();
        _pipelineLayoutLease.Dispose();
        _bindGroupLayoutLease.Dispose();
    }
}

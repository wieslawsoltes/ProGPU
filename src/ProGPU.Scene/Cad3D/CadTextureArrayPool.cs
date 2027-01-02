using System;
using System.Collections.Generic;
using ProGPU.Backend;
using Silk.NET.WebGPU;

namespace ProGPU.Scene.Cad3D
{
    /// <summary>
    /// Manages a WebGPU 2D texture array (<c>texture_2d_array&lt;f32&gt;</c>) providing
    /// bindless-style material texture indexing across all WebGPU backends with zero
    /// per-material bind-group switches. Layer 0 is neutral white (1,1,1,1) and layer 1
    /// is a flat tangent-space normal (0.5,0.5,1,1).
    /// </summary>
    public sealed unsafe class CadTextureArrayPool : IDisposable
    {
        public const uint DefaultTileSize = 256;
        public const uint MaxArrayLayers = 64;

        private readonly WgpuContext _context;
        private readonly uint _tileSize;
        private readonly uint _capacityLayers;
        private readonly Dictionary<TextureSlotKey, int> _residentSlots = new();
        private readonly byte[] _scratchRgba;
        private GpuTexture? _arrayTexture;
        private TextureView* _arrayView;
        private Sampler* _sampler;
        private int _nextLayer;
        private bool _disposed;

        private readonly record struct TextureSlotKey(object SourceKey, int Version, bool IsSrgb);

        public CadTextureArrayPool(
            WgpuContext context,
            uint tileSize = DefaultTileSize,
            uint capacityLayers = MaxArrayLayers)
        {
            ArgumentNullException.ThrowIfNull(context);
            _context = context;
            _tileSize = Math.Clamp(tileSize, 16u, 1024u);
            _capacityLayers = Math.Clamp(capacityLayers, 4u, 256u);
            _scratchRgba = new byte[_tileSize * _tileSize * 4u];
            InitializeResources();
        }

        public uint TileSize => _tileSize;
        public uint CapacityLayers => _capacityLayers;
        public int AllocatedLayerCount => _nextLayer;
        public TextureView* ArrayViewPtr => _arrayView;
        public Sampler* SamplerPtr => _sampler;

        private void InitializeResources()
        {
            _arrayTexture = new GpuTexture(
                _context,
                _tileSize,
                _tileSize,
                TextureFormat.Rgba8Unorm,
                TextureUsage.TextureBinding | TextureUsage.CopyDst,
                "CAD Bindless PBR Texture Array",
                sampleCount: 1,
                alphaMode: GpuTextureAlphaMode.Straight,
                depthOrArrayLayers: _capacityLayers,
                mipLevelCount: 1,
                dimension: GpuTextureDimension.Dimension2D);

            var viewDesc = new TextureViewDescriptor
            {
                Format = TextureFormat.Rgba8Unorm,
                Dimension = TextureViewDimension.Dimension2DArray,
                BaseMipLevel = 0,
                MipLevelCount = 1,
                BaseArrayLayer = 0,
                ArrayLayerCount = _capacityLayers,
                Aspect = TextureAspect.All,
            };
            _arrayView = _context.Api.TextureCreateView(_arrayTexture.TexturePtr, &viewDesc);
            if (_arrayView == null)
            {
                throw new InvalidOperationException("Failed to create CAD bindless texture_2d_array view.");
            }

            var samplerDesc = new SamplerDescriptor
            {
                AddressModeU = AddressMode.Repeat,
                AddressModeV = AddressMode.Repeat,
                AddressModeW = AddressMode.ClampToEdge,
                MagFilter = FilterMode.Linear,
                MinFilter = FilterMode.Linear,
                MipmapFilter = MipmapFilterMode.Linear,
                LodMinClamp = 0.0f,
                LodMaxClamp = 32.0f,
                Compare = CompareFunction.Undefined,
                MaxAnisotropy = 1,
            };
            _sampler = _context.Api.DeviceCreateSampler(_context.Device, &samplerDesc);
            if (_sampler == null)
            {
                throw new InvalidOperationException("Failed to create CAD bindless PBR sampler.");
            }

            // Layer 0: neutral white (255, 255, 255, 255)
            FillSolidLayer(0, 255, 255, 255, 255);
            // Layer 1: flat tangent normal (128, 128, 255, 255)
            FillSolidLayer(1, 128, 128, 255, 255);
            _nextLayer = 2;
        }

        private void FillSolidLayer(uint layer, byte r, byte g, byte b, byte a)
        {
            for (int i = 0; i < _scratchRgba.Length; i += 4)
            {
                _scratchRgba[i] = r;
                _scratchRgba[i + 1] = g;
                _scratchRgba[i + 2] = b;
                _scratchRgba[i + 3] = a;
            }
            WriteLayerPixels(layer, _scratchRgba);
        }

        /// <summary>
        /// Acquires or uploads a texture into the unified bindless texture array and returns its layer index,
        /// or -1 if no texture input was provided.
        /// </summary>
        public int AcquireLayer(CadTextureInput? input)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (input == null)
            {
                return -1;
            }

            object? keyObj = input.CacheKey ?? (object?)input.RgbaPixels ?? input.LeaseSource;
            if (keyObj == null)
            {
                return -1;
            }

            int version = input.Version;
            IProGpuTextureLease? lease = null;
            if (input.RgbaPixels == null && input.LeaseSource != null)
            {
                if (!input.LeaseSource.TryAcquireGpuTextureLease(out lease) || lease == null || lease.Texture.IsDisposed)
                {
                    lease?.Dispose();
                    return -1;
                }
                version = unchecked((int)lease.Texture.Generation);
            }

            try
            {
                var slotKey = new TextureSlotKey(keyObj, version, input.IsSrgb);
                if (_residentSlots.TryGetValue(slotKey, out int existingLayer))
                {
                    return existingLayer;
                }

                if (_nextLayer >= (int)_capacityLayers)
                {
                    // Pool full: reset dynamic user layers (keeping neutral layers 0..1)
                    _residentSlots.Clear();
                    _nextLayer = 2;
                }

                int assignedLayer = _nextLayer++;

                if (input.RgbaPixels != null && input.Width > 0 && input.Height > 0)
                {
                    ResampleRgbaIntoScratch(input.RgbaPixels, input.Width, input.Height);
                    WriteLayerPixels((uint)assignedLayer, _scratchRgba);
                    _residentSlots[slotKey] = assignedLayer;
                    return assignedLayer;
                }

                if (lease != null && lease.Texture.Format is TextureFormat.Rgba8Unorm or TextureFormat.Rgba8UnormSrgb or TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb)
                {
                    // If source texture matches tile size and format, copy directly on GPU; otherwise read & resample.
                    GpuTexture src = lease.Texture;
                    if (src.Width == _tileSize &&
                        src.Height == _tileSize &&
                        (src.Format == TextureFormat.Rgba8Unorm || src.Format == TextureFormat.Rgba8UnormSrgb) &&
                        src.Usage.HasFlag(TextureUsage.CopySrc))
                    {
                        CopyTextureToLayer(src, (uint)assignedLayer);
                        _residentSlots[slotKey] = assignedLayer;
                        return assignedLayer;
                    }

                    if (src.Usage.HasFlag(TextureUsage.CopySrc))
                    {
                        byte[] pixels = src.ReadPixels();
                        if (src.Format is TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb)
                        {
                            for (int i = 0; i + 3 < pixels.Length; i += 4)
                            {
                                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
                            }
                        }
                        ResampleRgbaIntoScratch(pixels, src.Width, src.Height);
                        WriteLayerPixels((uint)assignedLayer, _scratchRgba);
                        _residentSlots[slotKey] = assignedLayer;
                        return assignedLayer;
                    }
                }

                return 0;
            }
            finally
            {
                lease?.Dispose();
            }
        }

        private void ResampleRgbaIntoScratch(ReadOnlySpan<byte> src, uint srcW, uint srcH)
        {
            uint dstW = _tileSize;
            uint dstH = _tileSize;
            if (srcW == dstW && srcH == dstH && src.Length >= _scratchRgba.Length)
            {
                src[.._scratchRgba.Length].CopyTo(_scratchRgba);
                return;
            }

            float scaleX = (float)srcW / dstW;
            float scaleY = (float)srcH / dstH;
            for (uint y = 0; y < dstH; y++)
            {
                float fy = (y + 0.5f) * scaleY - 0.5f;
                int y0 = Math.Clamp((int)MathF.Floor(fy), 0, (int)srcH - 1);
                int y1 = Math.Clamp(y0 + 1, 0, (int)srcH - 1);
                float ty = Math.Clamp(fy - y0, 0f, 1f);

                for (uint x = 0; x < dstW; x++)
                {
                    float fx = (x + 0.5f) * scaleX - 0.5f;
                    int x0 = Math.Clamp((int)MathF.Floor(fx), 0, (int)srcW - 1);
                    int x1 = Math.Clamp(x0 + 1, 0, (int)srcW - 1);
                    float tx = Math.Clamp(fx - x0, 0f, 1f);

                    int idx00 = (y0 * (int)srcW + x0) * 4;
                    int idx10 = (y0 * (int)srcW + x1) * 4;
                    int idx01 = (y1 * (int)srcW + x0) * 4;
                    int idx11 = (y1 * (int)srcW + x1) * 4;
                    int dstIdx = ((int)y * (int)dstW + (int)x) * 4;

                    for (int c = 0; c < 4; c++)
                    {
                        float top = src[idx00 + c] + (src[idx10 + c] - src[idx00 + c]) * tx;
                        float bot = src[idx01 + c] + (src[idx11 + c] - src[idx01 + c]) * tx;
                        _scratchRgba[dstIdx + c] = (byte)Math.Clamp(MathF.Round(top + (bot - top) * ty), 0f, 255f);
                    }
                }
            }
        }

        private void WriteLayerPixels(uint layer, ReadOnlySpan<byte> rgba)
        {
            var dst = new ImageCopyTexture
            {
                Texture = _arrayTexture!.TexturePtr,
                MipLevel = 0,
                Origin = new Origin3D { X = 0, Y = 0, Z = layer },
                Aspect = TextureAspect.All,
            };
            var layout = new TextureDataLayout
            {
                Offset = 0,
                BytesPerRow = _tileSize * 4u,
                RowsPerImage = _tileSize,
            };
            var extent = new Extent3D
            {
                Width = _tileSize,
                Height = _tileSize,
                DepthOrArrayLayers = 1,
            };
            fixed (byte* ptr = rgba)
            {
                _context.Api.QueueWriteTexture(_context.Queue, &dst, ptr, (nuint)rgba.Length, &layout, &extent);
            }
        }

        private void CopyTextureToLayer(GpuTexture source, uint layer)
        {
            var encDesc = new CommandEncoderDescriptor();
            CommandEncoder* encoder = _context.Api.DeviceCreateCommandEncoder(_context.Device, &encDesc);
            var srcCopy = new ImageCopyTexture
            {
                Texture = source.TexturePtr,
                MipLevel = 0,
                Origin = new Origin3D { X = 0, Y = 0, Z = 0 },
                Aspect = TextureAspect.All,
            };
            var dstCopy = new ImageCopyTexture
            {
                Texture = _arrayTexture!.TexturePtr,
                MipLevel = 0,
                Origin = new Origin3D { X = 0, Y = 0, Z = layer },
                Aspect = TextureAspect.All,
            };
            var extent = new Extent3D
            {
                Width = _tileSize,
                Height = _tileSize,
                DepthOrArrayLayers = 1,
            };
            _context.Api.CommandEncoderCopyTextureToTexture(encoder, &srcCopy, &dstCopy, &extent);
            var cbDesc = new CommandBufferDescriptor();
            CommandBuffer* cb = _context.Api.CommandEncoderFinish(encoder, &cbDesc);
            _context.Submit(1, &cb);
            _context.Api.CommandBufferRelease(cb);
            _context.Api.CommandEncoderRelease(encoder);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _residentSlots.Clear();
            if (!_context.IsDisposed)
            {
                if (_arrayView != null)
                {
                    _context.Api.TextureViewRelease(_arrayView);
                    _arrayView = null;
                }
                if (_sampler != null)
                {
                    _context.Api.SamplerRelease(_sampler);
                    _sampler = null;
                }
            }
            _arrayTexture?.Dispose();
            _arrayTexture = null;
        }
    }
}

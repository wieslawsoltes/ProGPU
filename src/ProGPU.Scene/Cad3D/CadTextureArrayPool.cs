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
        public const uint MaxArrayLayers = 128;

        private readonly WgpuContext _context;
        private readonly uint _tileSize;
        private readonly uint _capacityLayers;
        private readonly uint _mipLevelCount;
        private readonly Dictionary<TextureSlotKey, int> _residentSlots = new();
        private readonly TextureSlotKey?[] _layerKeys;
        private readonly ulong[] _layerLastUsedFrame;
        private readonly byte[] _scratchRgba;
        private readonly byte[] _mipScratchA;
        private readonly byte[] _mipScratchB;
        private GpuTexture? _arrayTexture;
        private TextureView* _arrayView;
        private Sampler* _sampler;
        private int _nextLayer;
        private ulong _frameCounter = 1;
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
            _mipLevelCount = ComputeMipCount(_tileSize);
            _layerKeys = new TextureSlotKey?[_capacityLayers];
            _layerLastUsedFrame = new ulong[_capacityLayers];
            _scratchRgba = new byte[_tileSize * _tileSize * 4u];
            uint halfSize = Math.Max(1u, _tileSize / 2u);
            _mipScratchA = new byte[halfSize * halfSize * 4u];
            _mipScratchB = new byte[Math.Max(1u, halfSize / 2u) * Math.Max(1u, halfSize / 2u) * 4u];
            InitializeResources();
        }

        public uint TileSize => _tileSize;
        public uint CapacityLayers => _capacityLayers;
        public uint MipLevelCount => _mipLevelCount;
        public int AllocatedLayerCount => _nextLayer;
        public TextureView* ArrayViewPtr => _arrayView;
        public Sampler* SamplerPtr => _sampler;

        /// <summary>
        /// Advances the LRU frame clock so layers acquired during the current frame are
        /// protected from eviction when the pool reaches capacity.
        /// </summary>
        public void BeginFrame()
        {
            _frameCounter++;
        }

        private static uint ComputeMipCount(uint size)
        {
            uint mips = 1u;
            uint s = size;
            while (s > 1u)
            {
                s >>= 1;
                mips++;
            }
            return mips;
        }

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
                mipLevelCount: _mipLevelCount,
                dimension: GpuTextureDimension.Dimension2D);

            var viewDesc = new TextureViewDescriptor
            {
                Format = TextureFormat.Rgba8Unorm,
                Dimension = TextureViewDimension.Dimension2DArray,
                BaseMipLevel = 0,
                MipLevelCount = _mipLevelCount,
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
                LodMaxClamp = _mipLevelCount > 0 ? _mipLevelCount - 1 : 0.0f,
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
            _layerLastUsedFrame[0] = ulong.MaxValue;
            _layerLastUsedFrame[1] = ulong.MaxValue;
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
            WriteLayerWithMipmaps(layer, _scratchRgba);
        }

        private int AllocateOrEvictLayer(TextureSlotKey newKey)
        {
            if (_nextLayer < (int)_capacityLayers)
            {
                int slot = _nextLayer++;
                _layerKeys[slot] = newKey;
                _layerLastUsedFrame[slot] = _frameCounter;
                return slot;
            }

            // Evict least-recently-used dynamic layer (layers 2..capacity-1), never overwriting
            // pinned neutral layers 0..1 and preferring entries from older frames.
            int victim = 2;
            ulong oldestFrame = _layerLastUsedFrame[2];
            for (int i = 3; i < (int)_capacityLayers; i++)
            {
                if (_layerLastUsedFrame[i] < oldestFrame)
                {
                    oldestFrame = _layerLastUsedFrame[i];
                    victim = i;
                }
            }

            if (_layerKeys[victim] is { } evictedKey)
            {
                _residentSlots.Remove(evictedKey);
            }
            _layerKeys[victim] = newKey;
            _layerLastUsedFrame[victim] = _frameCounter;
            return victim;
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
                    _layerLastUsedFrame[existingLayer] = _frameCounter;
                    return existingLayer;
                }

                if (input.RgbaPixels != null && input.Width > 0 && input.Height > 0)
                {
                    int assignedLayer = AllocateOrEvictLayer(slotKey);
                    ResampleRgbaIntoScratch(input.RgbaPixels, input.Width, input.Height);
                    WriteLayerWithMipmaps((uint)assignedLayer, _scratchRgba);
                    _residentSlots[slotKey] = assignedLayer;
                    return assignedLayer;
                }

                if (lease != null &&
                    lease.Texture.Format is TextureFormat.Rgba8Unorm or TextureFormat.Rgba8UnormSrgb or TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb &&
                    lease.Texture.Usage.HasFlag(TextureUsage.CopySrc))
                {
                    GpuTexture src = lease.Texture;
                    int assignedLayer = AllocateOrEvictLayer(slotKey);
                    byte[] pixels = src.ReadPixels();
                    if (src.Format is TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb)
                    {
                        for (int i = 0; i + 3 < pixels.Length; i += 4)
                        {
                            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
                        }
                    }
                    ResampleRgbaIntoScratch(pixels, src.Width, src.Height);
                    WriteLayerWithMipmaps((uint)assignedLayer, _scratchRgba);
                    _residentSlots[slotKey] = assignedLayer;
                    return assignedLayer;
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

        private void WriteLayerWithMipmaps(uint layer, byte[] level0Rgba)
        {
            WriteMipPixels(layer, 0u, _tileSize, _tileSize, level0Rgba.AsSpan(0, (int)(_tileSize * _tileSize * 4u)));

            ReadOnlySpan<byte> prevSpan = level0Rgba;
            uint prevW = _tileSize;
            uint prevH = _tileSize;

            for (uint mip = 1u; mip < _mipLevelCount; mip++)
            {
                uint dstW = Math.Max(1u, prevW >> 1);
                uint dstH = Math.Max(1u, prevH >> 1);
                byte[] dstBuf = (mip & 1u) != 0u ? _mipScratchA : _mipScratchB;
                DownsampleBox2x2(prevSpan, prevW, prevH, dstBuf, dstW, dstH);
                int byteCount = (int)(dstW * dstH * 4u);
                WriteMipPixels(layer, mip, dstW, dstH, dstBuf.AsSpan(0, byteCount));
                prevSpan = dstBuf.AsSpan(0, byteCount);
                prevW = dstW;
                prevH = dstH;
            }
        }

        private static void DownsampleBox2x2(
            ReadOnlySpan<byte> src,
            uint srcW,
            uint srcH,
            byte[] dst,
            uint dstW,
            uint dstH)
        {
            for (uint y = 0; y < dstH; y++)
            {
                uint sy0 = Math.Min(y * 2u, srcH - 1u);
                uint sy1 = Math.Min(sy0 + 1u, srcH - 1u);
                for (uint x = 0; x < dstW; x++)
                {
                    uint sx0 = Math.Min(x * 2u, srcW - 1u);
                    uint sx1 = Math.Min(sx0 + 1u, srcW - 1u);
                    int i00 = (int)((sy0 * srcW + sx0) * 4u);
                    int i10 = (int)((sy0 * srcW + sx1) * 4u);
                    int i01 = (int)((sy1 * srcW + sx0) * 4u);
                    int i11 = (int)((sy1 * srcW + sx1) * 4u);
                    int o = (int)((y * dstW + x) * 4u);
                    for (int c = 0; c < 4; c++)
                    {
                        int sum = src[i00 + c] + src[i10 + c] + src[i01 + c] + src[i11 + c] + 2;
                        dst[o + c] = (byte)(sum >> 2);
                    }
                }
            }
        }

        private void WriteMipPixels(uint layer, uint mipLevel, uint width, uint height, ReadOnlySpan<byte> rgba)
        {
            var dst = new ImageCopyTexture
            {
                Texture = _arrayTexture!.TexturePtr,
                MipLevel = mipLevel,
                Origin = new Origin3D { X = 0, Y = 0, Z = layer },
                Aspect = TextureAspect.All,
            };
            var layout = new TextureDataLayout
            {
                Offset = 0,
                BytesPerRow = width * 4u,
                RowsPerImage = height,
            };
            var extent = new Extent3D
            {
                Width = width,
                Height = height,
                DepthOrArrayLayers = 1,
            };
            fixed (byte* ptr = rgba)
            {
                _context.Api.QueueWriteTexture(_context.Queue, &dst, ptr, (nuint)rgba.Length, &layout, &extent);
            }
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

using System;
using System.Diagnostics;
using System.Threading;
using Silk.NET.WebGPU;
using WgpuBuffer = Silk.NET.WebGPU.Buffer;

namespace ProGPU.Backend;

public unsafe sealed class GpuTextureReadbackBuffer : IDisposable
{
    public const int DefaultMapTimeoutMilliseconds = 30000;

    private readonly WgpuContext _context;
    private WgpuBuffer* _buffer;
    private uint _allocatedBufferSize;
    private bool _isMapActive;

    public GpuTextureReadbackBuffer(WgpuContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public uint Width { get; private set; }

    public uint Height { get; private set; }

    public uint DepthOrArrayLayers { get; private set; }

    public uint BytesPerPixel { get; private set; }

    public uint BytesPerRow { get; private set; }

    public uint BufferSize { get; private set; }

    public BufferMapAsyncStatus LastMapStatus { get; private set; } = BufferMapAsyncStatus.ValidationError;

    public bool LastMapTimedOut { get; private set; }

    public static uint AlignBytesPerRow(uint width, uint bytesPerPixel)
    {
        if (bytesPerPixel == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bytesPerPixel), "Bytes per pixel must be greater than zero.");
        }

        ulong unaligned = (ulong)width * bytesPerPixel;
        ulong aligned = (unaligned + 255UL) & ~255UL;
        if (aligned > uint.MaxValue)
        {
            throw new OverflowException("The aligned WebGPU readback row pitch exceeds UInt32.MaxValue.");
        }

        return (uint)aligned;
    }

    public void EnsureCapacity(uint width, uint height, uint bytesPerPixel = 4)
    {
        EnsureCapacity(width, height, depthOrArrayLayers: 1, bytesPerPixel);
    }

    public void EnsureCapacity(uint width, uint height, uint depthOrArrayLayers, uint bytesPerPixel = 4)
    {
        ThrowIfContextDisposed();

        width = Math.Max(1u, width);
        height = Math.Max(1u, height);
        depthOrArrayLayers = Math.Max(1u, depthOrArrayLayers);
        uint bytesPerRow = AlignBytesPerRow(width, bytesPerPixel);
        uint bufferSize = checked(bytesPerRow * height * depthOrArrayLayers);

        if (_buffer == null || _allocatedBufferSize < bufferSize)
        {
            QueueBufferDisposal();

            var bufferDesc = new BufferDescriptor
            {
                Usage = BufferUsage.MapRead | BufferUsage.CopyDst,
                Size = bufferSize,
                MappedAtCreation = false
            };

            _buffer = _context.CreateBuffer(&bufferDesc);
            if (_buffer == null)
            {
                throw new InvalidOperationException("Failed to create a WebGPU staging buffer for texture readback.");
            }
            _allocatedBufferSize = bufferSize;
        }

        // Retirement clears the previous layout. Publish the complete new layout
        // only after allocation or reuse succeeds, including pixel-format growth.
        Width = width;
        Height = height;
        DepthOrArrayLayers = depthOrArrayLayers;
        BytesPerPixel = bytesPerPixel;
        BytesPerRow = bytesPerRow;
        BufferSize = bufferSize;
    }

    public bool TryReadTextureRows(
        GpuTexture texture,
        uint width,
        uint height,
        void* destination,
        uint destinationBytesPerRow,
        uint bytesPerPixel = 4,
        int timeoutMilliseconds = DefaultMapTimeoutMilliseconds)
    {
        if (texture == null)
        {
            throw new ArgumentNullException(nameof(texture));
        }

        width = width == 0 ? texture.Width : width;
        height = height == 0 ? texture.Height : height;
        uint destinationBytesPerImage = checked(destinationBytesPerRow * height);

        return TryReadTextureRows(
            texture,
            width,
            height,
            depthOrArrayLayers: 1,
            mipLevel: 0,
            originDepthOrArrayLayer: 0,
            aspect: TextureAspect.All,
            destination,
            destinationBytesPerRow,
            destinationBytesPerImage,
            bytesPerPixel,
            timeoutMilliseconds);
    }

    public bool TryReadTextureRows(
        GpuTexture texture,
        uint width,
        uint height,
        uint depthOrArrayLayers,
        uint mipLevel,
        uint originDepthOrArrayLayer,
        TextureAspect aspect,
        void* destination,
        uint destinationBytesPerRow,
        uint destinationBytesPerImage,
        uint bytesPerPixel = 4,
        int timeoutMilliseconds = DefaultMapTimeoutMilliseconds)
    {
        if (texture == null)
        {
            throw new ArgumentNullException(nameof(texture));
        }

        if (!texture.Context.SharesDeviceWith(_context))
        {
            throw new InvalidOperationException(
                "Texture readback requires the source texture and readback buffer to use the same WebGPU device domain.");
        }

        if (texture.IsDisposed || _context.IsDisposed || destination == null)
        {
            return false;
        }

        if (!texture.Usage.HasFlag(TextureUsage.CopySrc))
        {
            throw new InvalidOperationException("Texture readback requires a texture created with CopySrc usage.");
        }

        if (mipLevel >= texture.MipLevelCount)
        {
            throw new ArgumentOutOfRangeException(nameof(mipLevel), "Texture mip level is outside the texture mip chain.");
        }

        uint sourceWidth = GetMipDimension(texture.Width, mipLevel);
        uint sourceHeight = GetMipDimension(texture.Height, mipLevel);
        width = width == 0 ? sourceWidth : width;
        height = height == 0 ? sourceHeight : height;
        if (width > sourceWidth || height > sourceHeight)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "Texture readback size exceeds the source mip bounds.");
        }

        uint sourceDepthOrArrayLayers = texture.Dimension == GpuTextureDimension.Dimension3D
            ? GetMipDimension(texture.DepthOrArrayLayers, mipLevel)
            : texture.DepthOrArrayLayers;
        depthOrArrayLayers = depthOrArrayLayers == 0 ? sourceDepthOrArrayLayers : depthOrArrayLayers;
        if (originDepthOrArrayLayer >= sourceDepthOrArrayLayers ||
            depthOrArrayLayers > sourceDepthOrArrayLayers - originDepthOrArrayLayer)
        {
            throw new ArgumentOutOfRangeException(
                nameof(depthOrArrayLayers),
                "Texture readback depth/array-layer range exceeds the source texture bounds.");
        }

        uint rowBytes = checked(width * bytesPerPixel);
        if (rowBytes > destinationBytesPerRow)
        {
            return false;
        }

        if ((ulong)destinationBytesPerRow * height > destinationBytesPerImage)
        {
            return false;
        }

        EnsureCapacity(width, height, depthOrArrayLayers, bytesPerPixel);
        if (_buffer == null)
        {
            return false;
        }

        CopyTextureToBuffer(texture, width, height, depthOrArrayLayers, mipLevel, originDepthOrArrayLayer, aspect);
        return TryMapAndCopyRows(
            destination,
            destinationBytesPerRow,
            destinationBytesPerImage,
            rowBytes,
            height,
            depthOrArrayLayers,
            timeoutMilliseconds);
    }

    public void Dispose()
    {
        QueueBufferDisposal();
        GC.SuppressFinalize(this);
    }

    internal void DisposeFromFinalizer()
    {
        // The original context drain destroys the buffer, ending any mapping.
        // A finalizer must not call BufferUnmap through the render-lock wrapper.
        QueueBufferDisposal(unmap: false);
        GC.SuppressFinalize(this);
    }

    private void CopyTextureToBuffer(
        GpuTexture texture,
        uint width,
        uint height,
        uint depthOrArrayLayers,
        uint mipLevel,
        uint originDepthOrArrayLayer,
        TextureAspect aspect)
    {
        ThrowIfContextDisposed();

        var encoderDesc = new CommandEncoderDescriptor();
        var encoder = _context.Api.DeviceCreateCommandEncoder(_context.Device, &encoderDesc);

        var copySrc = new ImageCopyTexture
        {
            Texture = texture.TexturePtr,
            MipLevel = mipLevel,
            Origin = new Origin3D { X = 0, Y = 0, Z = originDepthOrArrayLayer },
            Aspect = aspect
        };

        var copyDst = new ImageCopyBuffer
        {
            Buffer = _buffer,
            Layout = new TextureDataLayout
            {
                Offset = 0,
                BytesPerRow = BytesPerRow,
                RowsPerImage = height
            }
        };

        var copySize = new Extent3D
        {
            Width = width,
            Height = height,
            DepthOrArrayLayers = depthOrArrayLayers
        };

        _context.Api.CommandEncoderCopyTextureToBuffer(encoder, &copySrc, &copyDst, &copySize);

        var commandBufferDesc = new CommandBufferDescriptor();
        var commandBuffer = _context.Api.CommandEncoderFinish(encoder, &commandBufferDesc);

        _context.Submit(1, &commandBuffer);
        _context.Api.CommandBufferRelease(commandBuffer);
        _context.Api.CommandEncoderRelease(encoder);
    }

    private static uint GetMipDimension(uint dimension, uint mipLevel)
    {
        if (mipLevel >= 31)
        {
            return 1;
        }

        var shifted = dimension >> checked((int)mipLevel);
        return Math.Max(1u, shifted);
    }

    private bool TryMapAndCopyRows(
        void* destination,
        uint destinationBytesPerRow,
        uint destinationBytesPerImage,
        uint rowBytes,
        uint rowsPerImage,
        uint images,
        int timeoutMilliseconds)
    {
        LastMapStatus = BufferMapAsyncStatus.ValidationError;
        LastMapTimedOut = false;

        var mapTask = _context.Api.BufferMapAsyncTask(_buffer, MapMode.Read, 0, (nuint)BufferSize);

        var stopwatch = Stopwatch.StartNew();
        while (!mapTask.IsCompleted)
        {
            _context.PollDevice(wait: false);
            if (!mapTask.IsCompleted)
            {
                Thread.Yield();
            }
            if (stopwatch.ElapsedMilliseconds > timeoutMilliseconds)
            {
                LastMapTimedOut = true;
                QueueBufferDisposal();
                return false;
            }
        }

        LastMapStatus = mapTask.GetAwaiter().GetResult();
        if (LastMapStatus != BufferMapAsyncStatus.Success)
        {
            QueueBufferDisposal();
            return false;
        }

        _isMapActive = true;
        try
        {
            void* mappedPtr = _context.Api.BufferGetConstMappedRange(_buffer, 0, (nuint)BufferSize);
            if (mappedPtr == null)
            {
                return false;
            }

            byte* sourceBytes = (byte*)mappedPtr;
            byte* destinationBytes = (byte*)destination;
            for (uint image = 0; image < images; image++)
            {
                byte* sourceImage = sourceBytes + ((nuint)image * (nuint)rowsPerImage * (nuint)BytesPerRow);
                byte* destinationImage = destinationBytes + ((nuint)image * (nuint)destinationBytesPerImage);

                for (uint y = 0; y < rowsPerImage; y++)
                {
                    byte* sourceRow = sourceImage + ((nuint)y * (nuint)BytesPerRow);
                    byte* destinationRow = destinationImage + ((nuint)y * (nuint)destinationBytesPerRow);
                    System.Buffer.MemoryCopy(sourceRow, destinationRow, rowBytes, rowBytes);
                }
            }

            return true;
        }
        finally
        {
            UnmapActiveBuffer();
        }
    }

    private void QueueBufferDisposal(bool unmap = true)
    {
        if (_buffer == null)
        {
            return;
        }

        if (unmap) UnmapActiveBuffer();
        else _isMapActive = false;

        if (!_context.IsDisposed)
        {
            _context.QueueBufferDisposal((IntPtr)_buffer);
        }

        _buffer = null;
        _allocatedBufferSize = 0;
        Width = 0;
        Height = 0;
        DepthOrArrayLayers = 0;
        BytesPerPixel = 0;
        BytesPerRow = 0;
        BufferSize = 0;
    }

    private void UnmapActiveBuffer()
    {
        if (_buffer == null || !_isMapActive)
        {
            _isMapActive = false;
            return;
        }

        if (!_context.IsDisposed)
        {
            _context.Api.BufferUnmap(_buffer);
        }

        _isMapActive = false;
    }

    private void ThrowIfContextDisposed()
    {
        if (_context.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(WgpuContext));
        }
    }
}

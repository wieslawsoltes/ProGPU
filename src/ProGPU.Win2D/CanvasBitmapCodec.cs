using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using StbImageSharp;
using Windows.Graphics.DirectX;
using Windows.UI;

namespace Microsoft.Graphics.Canvas;

/// <summary>
/// Cross-platform pure-managed AOT-safe image encoding/decoding and pixel-format
/// conversion helpers used by <see cref="CanvasBitmap"/> and <see cref="CanvasRenderTarget"/>.
/// </summary>
internal static class CanvasBitmapCodec
{
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static (byte[] BgraBytes, int Width, int Height) DecodeToBgra8(
        byte[] encodedData,
        CanvasAlphaMode alphaMode)
    {
        ArgumentNullException.ThrowIfNull(encodedData);
        if (encodedData.Length == 0)
        {
            throw new InvalidDataException("Image stream is empty.");
        }

        ImageResult result = ImageResult.FromMemory(
            encodedData,
            ColorComponents.RedGreenBlueAlpha);
        int width = result.Width;
        int height = result.Height;
        byte[] rgba = result.Data;
        byte[] bgra = new byte[checked(width * height * 4)];

        for (int i = 0; i < bgra.Length; i += 4)
        {
            byte r = rgba[i];
            byte g = rgba[i + 1];
            byte b = rgba[i + 2];
            byte a = alphaMode == CanvasAlphaMode.Ignore ? (byte)255 : rgba[i + 3];

            if (alphaMode == CanvasAlphaMode.Premultiplied && a != 255)
            {
                r = (byte)((r * a + 127) / 255);
                g = (byte)((g * a + 127) / 255);
                b = (byte)((b * a + 127) / 255);
            }

            bgra[i] = b;
            bgra[i + 1] = g;
            bgra[i + 2] = r;
            bgra[i + 3] = a;
        }

        return (bgra, width, height);
    }

    public static CanvasBitmapFileFormat ResolveFileFormat(
        string fileName,
        CanvasBitmapFileFormat requested)
    {
        if (requested != CanvasBitmapFileFormat.Auto)
        {
            return requested;
        }

        string ext = Path.GetExtension(fileName);
        if (ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
        {
            return CanvasBitmapFileFormat.Bmp;
        }
        if (ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            return CanvasBitmapFileFormat.Jpeg;
        }
        if (ext.Equals(".gif", StringComparison.OrdinalIgnoreCase))
        {
            return CanvasBitmapFileFormat.Gif;
        }
        if (ext.Equals(".tif", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".tiff", StringComparison.OrdinalIgnoreCase))
        {
            return CanvasBitmapFileFormat.Tiff;
        }
        return CanvasBitmapFileFormat.Png;
    }

    public static void Encode(
        Stream destination,
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        DirectXPixelFormat format,
        CanvasAlphaMode alphaMode,
        CanvasBitmapFileFormat fileFormat)
    {
        ArgumentNullException.ThrowIfNull(destination);
        byte[] rgba = ConvertToStraightRgba8(pixels, width, height, format, alphaMode);
        CanvasBitmapFileFormat resolved = fileFormat == CanvasBitmapFileFormat.Auto
            ? CanvasBitmapFileFormat.Png
            : fileFormat;

        switch (resolved)
        {
            case CanvasBitmapFileFormat.Bmp:
                EncodeBmp32(destination, rgba, width, height);
                break;
            case CanvasBitmapFileFormat.Png:
            case CanvasBitmapFileFormat.Jpeg:
            case CanvasBitmapFileFormat.Gif:
            case CanvasBitmapFileFormat.Tiff:
            case CanvasBitmapFileFormat.JpegXR:
                EncodePng(destination, rgba, width, height);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fileFormat));
        }
    }

    public static Color[] ConvertPixelsToColors(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        DirectXPixelFormat format)
    {
        int count = checked(width * height);
        var colors = new Color[count];
        switch (format)
        {
            case DirectXPixelFormat.B8G8R8A8UIntNormalized:
            case DirectXPixelFormat.B8G8R8A8UIntNormalizedSrgb:
                for (int i = 0; i < count; i++)
                {
                    int o = i * 4;
                    colors[i] = Color.FromArgb(pixels[o + 3], pixels[o + 2], pixels[o + 1], pixels[o]);
                }
                break;
            case DirectXPixelFormat.B8G8R8X8UIntNormalized:
            case DirectXPixelFormat.B8G8R8X8UIntNormalizedSrgb:
                for (int i = 0; i < count; i++)
                {
                    int o = i * 4;
                    colors[i] = Color.FromArgb(255, pixels[o + 2], pixels[o + 1], pixels[o]);
                }
                break;
            case DirectXPixelFormat.R8G8B8A8UIntNormalized:
            case DirectXPixelFormat.R8G8B8A8UIntNormalizedSrgb:
                for (int i = 0; i < count; i++)
                {
                    int o = i * 4;
                    colors[i] = Color.FromArgb(pixels[o + 3], pixels[o], pixels[o + 1], pixels[o + 2]);
                }
                break;
            case DirectXPixelFormat.A8UIntNormalized:
                for (int i = 0; i < count; i++)
                {
                    colors[i] = Color.FromArgb(pixels[i], 255, 255, 255);
                }
                break;
            case DirectXPixelFormat.R8UIntNormalized:
                for (int i = 0; i < count; i++)
                {
                    byte v = pixels[i];
                    colors[i] = Color.FromArgb(255, v, v, v);
                }
                break;
            case DirectXPixelFormat.R16G16B16A16Float:
                for (int i = 0; i < count; i++)
                {
                    int o = i * 8;
                    float r = (float)BinaryPrimitives.ReadHalfLittleEndian(pixels.Slice(o, 2));
                    float g = (float)BinaryPrimitives.ReadHalfLittleEndian(pixels.Slice(o + 2, 2));
                    float b = (float)BinaryPrimitives.ReadHalfLittleEndian(pixels.Slice(o + 4, 2));
                    float a = (float)BinaryPrimitives.ReadHalfLittleEndian(pixels.Slice(o + 6, 2));
                    colors[i] = Color.FromArgb(ToByte(a), ToByte(r), ToByte(g), ToByte(b));
                }
                break;
            case DirectXPixelFormat.R32G32B32A32Float:
                for (int i = 0; i < count; i++)
                {
                    int o = i * 16;
                    float r = BinaryPrimitives.ReadSingleLittleEndian(pixels.Slice(o, 4));
                    float g = BinaryPrimitives.ReadSingleLittleEndian(pixels.Slice(o + 4, 4));
                    float b = BinaryPrimitives.ReadSingleLittleEndian(pixels.Slice(o + 8, 4));
                    float a = BinaryPrimitives.ReadSingleLittleEndian(pixels.Slice(o + 12, 4));
                    colors[i] = Color.FromArgb(ToByte(a), ToByte(r), ToByte(g), ToByte(b));
                }
                break;
            default:
                throw new NotSupportedException($"Pixel format '{format}' cannot be converted to Color[].");
        }
        return colors;
    }

    public static void ConvertColorsToPixels(
        ReadOnlySpan<Color> colors,
        Span<byte> destination,
        DirectXPixelFormat format)
    {
        switch (format)
        {
            case DirectXPixelFormat.R8G8B8A8UIntNormalized:
            case DirectXPixelFormat.R8G8B8A8UIntNormalizedSrgb:
                for (int i = 0; i < colors.Length; i++)
                {
                    Color c = colors[i];
                    int o = i * 4;
                    destination[o] = c.R;
                    destination[o + 1] = c.G;
                    destination[o + 2] = c.B;
                    destination[o + 3] = c.A;
                }
                break;
            case DirectXPixelFormat.B8G8R8A8UIntNormalized:
            case DirectXPixelFormat.B8G8R8A8UIntNormalizedSrgb:
                for (int i = 0; i < colors.Length; i++)
                {
                    Color c = colors[i];
                    int o = i * 4;
                    destination[o] = c.B;
                    destination[o + 1] = c.G;
                    destination[o + 2] = c.R;
                    destination[o + 3] = c.A;
                }
                break;
            case DirectXPixelFormat.B8G8R8X8UIntNormalized:
            case DirectXPixelFormat.B8G8R8X8UIntNormalizedSrgb:
                for (int i = 0; i < colors.Length; i++)
                {
                    Color c = colors[i];
                    int o = i * 4;
                    destination[o] = c.B;
                    destination[o + 1] = c.G;
                    destination[o + 2] = c.R;
                    destination[o + 3] = 255;
                }
                break;
            case DirectXPixelFormat.A8UIntNormalized:
                for (int i = 0; i < colors.Length; i++)
                {
                    destination[i] = colors[i].A;
                }
                break;
            case DirectXPixelFormat.R8UIntNormalized:
                for (int i = 0; i < colors.Length; i++)
                {
                    destination[i] = colors[i].R;
                }
                break;
            case DirectXPixelFormat.R16G16B16A16Float:
                for (int i = 0; i < colors.Length; i++)
                {
                    Color c = colors[i];
                    int o = i * 8;
                    BinaryPrimitives.WriteHalfLittleEndian(destination.Slice(o, 2), (Half)(c.R / 255f));
                    BinaryPrimitives.WriteHalfLittleEndian(destination.Slice(o + 2, 2), (Half)(c.G / 255f));
                    BinaryPrimitives.WriteHalfLittleEndian(destination.Slice(o + 4, 2), (Half)(c.B / 255f));
                    BinaryPrimitives.WriteHalfLittleEndian(destination.Slice(o + 6, 2), (Half)(c.A / 255f));
                }
                break;
            case DirectXPixelFormat.R32G32B32A32Float:
                for (int i = 0; i < colors.Length; i++)
                {
                    Color c = colors[i];
                    int o = i * 16;
                    BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o, 4), c.R / 255f);
                    BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o + 4, 4), c.G / 255f);
                    BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o + 8, 4), c.B / 255f);
                    BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o + 12, 4), c.A / 255f);
                }
                break;
            default:
                throw new NotSupportedException($"Pixel format '{format}' cannot be written from Color[].");
        }
    }

    private static byte[] ConvertToStraightRgba8(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        DirectXPixelFormat format,
        CanvasAlphaMode alphaMode)
    {
        Color[] colors = ConvertPixelsToColors(pixels, width, height, format);
        byte[] rgba = new byte[checked(colors.Length * 4)];
        for (int i = 0; i < colors.Length; i++)
        {
            Color c = colors[i];
            byte r = c.R;
            byte g = c.G;
            byte b = c.B;
            byte a = alphaMode == CanvasAlphaMode.Ignore ? (byte)255 : c.A;
            if (alphaMode == CanvasAlphaMode.Premultiplied && a > 0 && a < 255)
            {
                r = (byte)Math.Min(255, (r * 255 + a / 2) / a);
                g = (byte)Math.Min(255, (g * 255 + a / 2) / a);
                b = (byte)Math.Min(255, (b * 255 + a / 2) / a);
            }
            int o = i * 4;
            rgba[o] = r;
            rgba[o + 1] = g;
            rgba[o + 2] = b;
            rgba[o + 3] = a;
        }
        return rgba;
    }

    private static void EncodeBmp32(Stream stream, byte[] rgba, int width, int height)
    {
        int pixelDataSize = checked(width * height * 4);
        int fileSize = 54 + pixelDataSize;
        Span<byte> header = stackalloc byte[54];
        header.Clear();
        header[0] = (byte)'B';
        header[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(2, 4), fileSize);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(10, 4), 54);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(14, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(18, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(22, 4), -height); // top-down
        BinaryPrimitives.WriteInt16LittleEndian(header.Slice(26, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(header.Slice(28, 2), 32);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(34, 4), pixelDataSize);
        stream.Write(header);

        byte[] bgra = new byte[pixelDataSize];
        for (int i = 0; i < pixelDataSize; i += 4)
        {
            bgra[i] = rgba[i + 2];
            bgra[i + 1] = rgba[i + 1];
            bgra[i + 2] = rgba[i];
            bgra[i + 3] = rgba[i + 3];
        }
        stream.Write(bgra, 0, bgra.Length);
    }

    private static void EncodePng(Stream stream, byte[] rgba, int width, int height)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        stream.Write(signature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(4, 4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WritePngChunk(stream, "IHDR"u8, ihdr);

        int rowBytes = checked(width * 4);
        byte[] raw = new byte[checked(height * (rowBytes + 1))];
        for (int y = 0; y < height; y++)
        {
            int dstRow = y * (rowBytes + 1);
            raw[dstRow] = 0; // filter None
            Buffer.BlockCopy(rgba, y * rowBytes, raw, dstRow + 1, rowBytes);
        }

        using var idatBuffer = new MemoryStream();
        using (var zlib = new ZLibStream(idatBuffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(raw, 0, raw.Length);
        }
        WritePngChunk(stream, "IDAT"u8, idatBuffer.ToArray());
        WritePngChunk(stream, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    private static void WritePngChunk(Stream stream, ReadOnlySpan<byte> chunkType, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        stream.Write(lenBytes);
        stream.Write(chunkType);
        if (!data.IsEmpty)
        {
            stream.Write(data);
        }

        uint crc = 0xFFFF_FFFFU;
        for (int i = 0; i < chunkType.Length; i++)
        {
            crc = Crc32Table[(crc ^ chunkType[i]) & 0xFFU] ^ (crc >> 8);
        }
        for (int i = 0; i < data.Length; i++)
        {
            crc = Crc32Table[(crc ^ data[i]) & 0xFFU] ^ (crc >> 8);
        }
        crc ^= 0xFFFF_FFFFU;

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1U) != 0 ? 0xEDB8_8320U ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }

    private static byte ToByte(float value) =>
        (byte)Math.Clamp((int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f), 0, 255);
}

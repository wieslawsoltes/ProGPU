using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ProGPU.Backend;

namespace ProGPU.Media.Editing;

internal enum MediaPngPixelOrder
{
    Rgba,
    Bgra
}

/// <summary>
/// Optional PNG 3rd Edition color-management and HDR metadata chunks
/// (<c>cICP</c>, <c>iCCP</c>, <c>sRGB</c>, <c>cLLi</c>, <c>mDCv</c>) written before <c>IDAT</c>.
/// </summary>
public readonly record struct MediaPngColorOptions(
    ProGpuColorSpace? ColorSpace = null,
    HdrDisplayMetadata? HdrMetadata = null,
    byte[]? IccProfileBytes = null,
    string IccProfileName = "ProGPU ICC Profile");

/// <summary>
/// Dependency-free PNG boundary shared by native thumbnail providers on
/// platforms without a suitable system image encoder. Input rows are consumed
/// directly; one pooled converted row and the required compressed/output byte
/// stores are retained.
/// </summary>
/// <remarks>
/// For P pixels and B encoded bytes, encoding is O(P + B) time and O(W + B)
/// working storage for row width W. CRC lookup is O(1) process-wide storage.
/// This is intentionally an encoded-result boundary, never a frame hot path.
/// </remarks>
internal static class MediaPngEncoder
{
    private static readonly uint[] s_crcTable =
        CreateCrcTable();
    private static ReadOnlySpan<byte> Signature =>
        [137, 80, 78, 71, 13, 10, 26, 10];
    private static ReadOnlySpan<byte> Ihdr =>
        "IHDR"u8;
    private static ReadOnlySpan<byte> Cicp =>
        "cICP"u8;
    private static ReadOnlySpan<byte> Iccp =>
        "iCCP"u8;
    private static ReadOnlySpan<byte> SrgbChunk =>
        "sRGB"u8;
    private static ReadOnlySpan<byte> Mdcv =>
        "mDCv"u8;
    private static ReadOnlySpan<byte> Clli =>
        "cLLi"u8;
    private static ReadOnlySpan<byte> Idat =>
        "IDAT"u8;
    private static ReadOnlySpan<byte> Iend =>
        "IEND"u8;

    internal static byte[] Encode(
        ReadOnlySpan<byte> pixels,
        uint width,
        uint height,
        uint rowStride,
        MediaPngPixelOrder pixelOrder) =>
        Encode(pixels, width, height, rowStride, pixelOrder, colorOptions: null);

    internal static byte[] Encode(
        ReadOnlySpan<byte> pixels,
        uint width,
        uint height,
        uint rowStride,
        MediaPngPixelOrder pixelOrder,
        MediaPngColorOptions? colorOptions)
    {
        if (width == 0 ||
            height == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "PNG dimensions must be non-zero.");
        }
        if (!Enum.IsDefined(pixelOrder))
        {
            throw new ArgumentOutOfRangeException(
                nameof(pixelOrder));
        }

        int rowBytes =
            checked((int)width * 4);
        if (rowStride < rowBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rowStride),
                "PNG input stride is smaller than one RGBA row.");
        }
        int requiredLength =
            checked(
                (int)(
                    (ulong)(height - 1) *
                    rowStride +
                    (uint)rowBytes));
        if (pixels.Length < requiredLength)
        {
            throw new ArgumentException(
                "PNG input does not contain every declared row.",
                nameof(pixels));
        }

        byte[] row =
            ArrayPool<byte>.Shared.Rent(
                checked(rowBytes + 1));
        try
        {
            using var compressed =
                new MemoryStream();
            using (var zlib =
                   new ZLibStream(
                       compressed,
                       CompressionLevel.Fastest,
                       leaveOpen: true))
            {
                row[0] = 0;
                for (uint y = 0;
                     y < height;
                     y++)
                {
                    ReadOnlySpan<byte> source =
                        pixels.Slice(
                            checked((int)(y * rowStride)),
                            rowBytes);
                    Span<byte> destination =
                        row.AsSpan(1, rowBytes);
                    if (pixelOrder ==
                        MediaPngPixelOrder.Rgba)
                    {
                        source.CopyTo(destination);
                    }
                    else
                    {
                        ConvertBgraToRgba(
                            source,
                            destination);
                    }
                    zlib.Write(
                        row.AsSpan(
                            0,
                            rowBytes + 1));
                }
            }

            return AssemblePng(
                width,
                height,
                bitDepth: 8,
                compressed.GetBuffer().AsSpan(0, checked((int)compressed.Length)),
                colorOptions);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(row);
        }
    }

    /// <summary>
    /// Encodes 16-bit-per-channel straight/premultiplied RGBA pixels (native little-endian <see cref="ushort"/>
    /// converted to PNG network big-endian) with PNG 3rd Edition HDR/wide-gamut metadata chunks
    /// (<c>cICP</c>, <c>iCCP</c>, <c>mDCv</c>, <c>cLLi</c>).
    /// </summary>
    internal static byte[] EncodeRgba16(
        ReadOnlySpan<ushort> rgba16Pixels,
        uint width,
        uint height,
        MediaPngColorOptions? colorOptions = null)
    {
        if (width == 0 || height == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "PNG dimensions must be non-zero.");
        }

        int channelsPerRow = checked((int)width * 4);
        int requiredChannels = checked((int)((ulong)height * (uint)channelsPerRow));
        if (rgba16Pixels.Length < requiredChannels)
        {
            throw new ArgumentException("PNG 16-bit input does not contain every declared pixel.", nameof(rgba16Pixels));
        }

        int rowBytes = checked(channelsPerRow * 2);
        byte[] row = ArrayPool<byte>.Shared.Rent(checked(rowBytes + 1));
        try
        {
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                row[0] = 0;
                for (uint y = 0; y < height; y++)
                {
                    ReadOnlySpan<ushort> src = rgba16Pixels.Slice(checked((int)(y * (uint)channelsPerRow)), channelsPerRow);
                    Span<byte> dst = row.AsSpan(1, rowBytes);
                    for (int i = 0; i < channelsPerRow; i++)
                    {
                        BinaryPrimitives.WriteUInt16BigEndian(dst.Slice(i * 2, 2), src[i]);
                    }
                    zlib.Write(row.AsSpan(0, rowBytes + 1));
                }
            }

            return AssemblePng(
                width,
                height,
                bitDepth: 16,
                compressed.GetBuffer().AsSpan(0, checked((int)compressed.Length)),
                colorOptions);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(row);
        }
    }

    private static byte[] AssemblePng(
        uint width,
        uint height,
        byte bitDepth,
        ReadOnlySpan<byte> compressedData,
        MediaPngColorOptions? colorOptions)
    {
        int capacity = checked((int)Math.Min(int.MaxValue, compressedData.Length + 256));
        using var output = new MemoryStream(capacity);
        output.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], height);
        header[8] = bitDepth;
        header[9] = 6; // RGBA
        WriteChunk(output, Ihdr, header);

        if (colorOptions is { } opts)
        {
            WriteColorChunks(output, in opts);
        }

        WriteChunk(output, Idat, compressedData);
        WriteChunk(output, Iend, ReadOnlySpan<byte>.Empty);
        return output.ToArray();
    }

    private static void WriteColorChunks(Stream output, in MediaPngColorOptions opts)
    {
        var cs = opts.ColorSpace;
        if (cs is not null && TryEncodeCicp(cs, out byte primaries, out byte transfer))
        {
            Span<byte> cicp = stackalloc byte[4] { primaries, transfer, 0, 1 }; // Matrix=0 (RGB), FullRange=1
            WriteChunk(output, Cicp, cicp);
        }

        byte[]? iccBytes = opts.IccProfileBytes ?? cs?.IccProfile?.ToBytes();
        if (iccBytes is { Length: > 0 })
        {
            WriteIccpChunk(output, opts.IccProfileName, iccBytes);
        }
        else if (cs is not null && cs.Equals(ProGpuColorSpace.Srgb))
        {
            Span<byte> srgbIntent = stackalloc byte[1] { 0 }; // Perceptual
            WriteChunk(output, SrgbChunk, srgbIntent);
        }

        if (opts.HdrMetadata is { } hdr)
        {
            var meta = hdr.Sanitize();
            // PNG 3rd Edition mDCv chunk (24 bytes): R, G, B, W chromaticities in 0.00002 units + max/min luminance in 0.0001 cd/m^2
            Span<byte> mdcv = stackalloc byte[24];
            if (cs?.Gamut == ColorGamut.DisplayP3)
            {
                // Display P3 primaries: R(0.680,0.320), G(0.265,0.690), B(0.150,0.060), D65(0.3127,0.3290)
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[0..2], 34000);
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[2..4], 16000);
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[4..6], 13250);
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[6..8], 34500);
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[8..10], 7500);
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[10..12], 3000);
            }
            else
            {
                // Rec.2020 primaries: R(0.708,0.292), G(0.170,0.797), B(0.131,0.046), D65(0.3127,0.3290)
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[0..2], 35400);
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[2..4], 14600);
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[4..6], 8500);
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[6..8], 39850);
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[8..10], 6550);
                BinaryPrimitives.WriteUInt16BigEndian(mdcv[10..12], 2300);
            }
            BinaryPrimitives.WriteUInt16BigEndian(mdcv[12..14], 15635);
            BinaryPrimitives.WriteUInt16BigEndian(mdcv[14..16], 16450);
            BinaryPrimitives.WriteUInt32BigEndian(mdcv[16..20], (uint)Math.Clamp(Math.Round(meta.MaxLuminanceNits * 10000.0), 0, uint.MaxValue));
            BinaryPrimitives.WriteUInt32BigEndian(mdcv[20..24], (uint)Math.Clamp(Math.Round(meta.MinLuminanceNits * 10000.0), 0, uint.MaxValue));
            WriteChunk(output, Mdcv, mdcv);

            if (meta.MaxContentLightLevelNits > 0f || meta.MaxFrameAverageLightLevelNits > 0f)
            {
                // PNG 3rd Edition cLLi chunk (8 bytes): MaxCLL and MaxFALL in 0.0001 cd/m^2
                Span<byte> clli = stackalloc byte[8];
                BinaryPrimitives.WriteUInt32BigEndian(clli[0..4], (uint)Math.Clamp(Math.Round(meta.MaxContentLightLevelNits * 10000.0), 0, uint.MaxValue));
                BinaryPrimitives.WriteUInt32BigEndian(clli[4..8], (uint)Math.Clamp(Math.Round(meta.MaxFrameAverageLightLevelNits * 10000.0), 0, uint.MaxValue));
                WriteChunk(output, Clli, clli);
            }
        }
    }

    private static void WriteIccpChunk(Stream output, string profileName, byte[] iccBytes)
    {
        string safeName = string.IsNullOrWhiteSpace(profileName) ? "ProGPU ICC Profile" : profileName.Trim();
        if (safeName.Length > 79) safeName = safeName[..79];
        byte[] nameBytes = Encoding.Latin1.GetBytes(safeName);

        using var compressedIcc = new MemoryStream();
        using (var zlib = new ZLibStream(compressedIcc, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(iccBytes, 0, iccBytes.Length);
        }

        byte[] payload = new byte[nameBytes.Length + 2 + compressedIcc.Length];
        Buffer.BlockCopy(nameBytes, 0, payload, 0, nameBytes.Length);
        payload[nameBytes.Length] = 0; // null terminator
        payload[nameBytes.Length + 1] = 0; // deflate compression method
        Buffer.BlockCopy(compressedIcc.GetBuffer(), 0, payload, nameBytes.Length + 2, checked((int)compressedIcc.Length));
        WriteChunk(output, Iccp, payload);
    }

    private static bool TryEncodeCicp(ProGpuColorSpace cs, out byte primaries, out byte transfer)
    {
        primaries = cs.Gamut switch
        {
            ColorGamut.Srgb => 1,      // BT.709 / sRGB
            ColorGamut.Rec2020 => 9,   // BT.2020
            ColorGamut.DisplayP3 => 12, // Display P3
            _ => 0
        };
        transfer = cs.Transfer.Kind switch
        {
            ColorTransferFunction.Bt709 => 1,
            ColorTransferFunction.Linear => 8,
            ColorTransferFunction.Srgb => 13,
            ColorTransferFunction.Pq => 16,
            ColorTransferFunction.Hlg => 18,
            _ => 0
        };
        return primaries != 0 && transfer != 0;
    }

    private static void ConvertBgraToRgba(
        ReadOnlySpan<byte> source,
        Span<byte> destination)
    {
        for (int offset = 0;
             offset < source.Length;
             offset += 4)
        {
            destination[offset] =
                source[offset + 2];
            destination[offset + 1] =
                source[offset + 1];
            destination[offset + 2] =
                source[offset];
            destination[offset + 3] =
                source[offset + 3];
        }
    }

    private static void WriteChunk(
        Stream output,
        ReadOnlySpan<byte> type,
        ReadOnlySpan<byte> data)
    {
        Span<byte> number =
            stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(
            number,
            checked((uint)data.Length));
        output.Write(number);
        output.Write(type);
        output.Write(data);

        uint crc = uint.MaxValue;
        crc = UpdateCrc(crc, type);
        crc = UpdateCrc(crc, data);
        BinaryPrimitives.WriteUInt32BigEndian(
            number,
            ~crc);
        output.Write(number);
    }

    private static uint UpdateCrc(
        uint crc,
        ReadOnlySpan<byte> bytes)
    {
        for (int index = 0;
             index < bytes.Length;
             index++)
        {
            crc =
                s_crcTable[
                    (crc ^ bytes[index]) & 0xff] ^
                (crc >> 8);
        }
        return crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table =
            new uint[256];
        for (uint index = 0;
             index < table.Length;
             index++)
        {
            uint value = index;
            for (int bit = 0;
                 bit < 8;
                 bit++)
            {
                value =
                    (value & 1) != 0
                        ? 0xedb8_8320u ^
                          (value >> 1)
                        : value >> 1;
            }
            table[index] = value;
        }
        return table;
    }
}

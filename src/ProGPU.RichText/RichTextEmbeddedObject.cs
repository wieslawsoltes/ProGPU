namespace ProGPU.RichText;

/// <summary>Immutable framework-neutral payload for an inline embedded image/object replacement character.</summary>
public sealed class RichTextEmbeddedObject
{
    private readonly byte[] _data;

    public RichTextEmbeddedObject(
        int width,
        int height,
        int ascent,
        RichTextVerticalAlignment verticalAlignment,
        string? alternateText,
        ReadOnlySpan<byte> data)
    {
        Width = width;
        Height = height;
        Ascent = ascent;
        VerticalAlignment = verticalAlignment;
        AlternateText = alternateText ?? string.Empty;
        _data = data.ToArray();
        HasSupportedImageHeader = IsSupportedEncodedImage(_data);
    }

    public int Width { get; }
    public int Height { get; }
    public int Ascent { get; }
    public RichTextVerticalAlignment VerticalAlignment { get; }
    public string AlternateText { get; }
    public ReadOnlyMemory<byte> Data => _data;
    public bool HasSupportedImageHeader { get; }

    public static bool IsSupportedEncodedImage(ReadOnlySpan<byte> data) =>
        (data.Length >= 8 && data[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) ||
        (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) ||
        (data.Length >= 6 && (data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8))) ||
        (data.Length >= 2 && data[0] == (byte)'B' && data[1] == (byte)'M');
}

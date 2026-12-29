namespace ProGPU.RichText;

/// <summary>Framework-neutral 8-bit sRGB/RGBA color value used by rich-text formatting and RTF tables.</summary>
public readonly record struct RichTextColor(byte Red, byte Green, byte Blue, byte Alpha = 255);

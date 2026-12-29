namespace ProGPU.RichText;

/// <summary>Immutable styled span; text storage is shared by undo snapshots.</summary>
public readonly record struct RichTextSpan(string Text, RichTextStyle Style);

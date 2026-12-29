namespace ProGPU.RichText;

/// <summary>Describes a coalesced edit transaction recorded by a rich-text buffer.</summary>
public readonly record struct RichTextBufferChange(
    int Start,
    int OldLength,
    int NewLength,
    bool TextChanged,
    bool RequiresFullProjection);

namespace ProGPU.RichText;

/// <summary>Framework-neutral tab stop descriptor for rich-text paragraphs.</summary>
public readonly record struct RichTextTab(
    float Position,
    RichTextTabAlignment Alignment,
    RichTextTabLeader Leader);

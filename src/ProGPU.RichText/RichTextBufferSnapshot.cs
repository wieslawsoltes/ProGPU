namespace ProGPU.RichText;

/// <summary>Immutable snapshot of styled spans captured from a <see cref="RichTextBuffer"/>.</summary>
public sealed class RichTextBufferSnapshot
{
    internal RichTextBufferSnapshot(RichTextSpan[] spans, int length)
    {
        SpanArray = spans;
        Length = length;
    }

    internal RichTextSpan[] SpanArray { get; }
    public IReadOnlyList<RichTextSpan> Spans => SpanArray;
    public int Length { get; }
}

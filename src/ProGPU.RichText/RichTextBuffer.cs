namespace ProGPU.RichText;

/// <summary>
/// Framework-neutral run-oriented mutable storage for rich editing. Inserts, deletes, formatting,
/// and undo operate on styled spans rather than materializing one object per character.
/// </summary>
public sealed class RichTextBuffer
{
    private readonly struct SpanAdapter : IRichTextSpanAdapter<RichTextSpan, RichTextStyle>
    {
        public static string GetText(RichTextSpan span) => span.Text;
        public static RichTextStyle GetStyle(RichTextSpan span) => span.Style;
        public static RichTextSpan Create(string text, RichTextStyle style) => new(text, style);
    }

    private readonly RichTextSpanBuffer<RichTextSpan, RichTextStyle, SpanAdapter> _core = new();

    public event Action<RichTextBufferChange>? TextReplaced
    {
        add => _core.TextReplaced += value;
        remove => _core.TextReplaced -= value;
    }

    public IReadOnlyList<RichTextSpan> Spans => _core.Spans;
    public int Length => _core.Length;
    public long Version => _core.Version;
    public char this[int index] => _core[index];

    public void Reset(IEnumerable<RichTextSpan> spans) => _core.Reset(spans);
    public void SetText(string? text, RichTextStyle style) => _core.SetText(text, style);
    public RichTextStyle GetStyleAt(int position, RichTextStyle fallback) => _core.GetStyleAt(position, fallback);
    public void Insert(int position, string? text, RichTextStyle style) => _core.Insert(position, text, style);
    public void Delete(int start, int length) => _core.Delete(start, length);
    public void SetStyle(int start, int length, Func<RichTextStyle, RichTextStyle> transform) => _core.SetStyle(start, length, transform);
    public bool AllStyles(int start, int length, Func<RichTextStyle, bool> predicate) => _core.AllStyles(start, length, predicate);
    public bool AnyStyle(int start, int length, Func<RichTextStyle, bool> predicate) => _core.AnyStyle(start, length, predicate);
    public string GetText() => _core.GetText();
    public string GetText(int start, int length) => _core.GetText(start, length);
    public RichTextSpan[] GetSpans(int start, int length) => _core.GetSpans(start, length);
    public int Replace(int start, int length, IReadOnlyList<RichTextSpan> replacement) => _core.Replace(start, length, replacement);

    public RichTextBufferSnapshot CreateSnapshot()
    {
        (RichTextSpan[] spans, int length) = _core.CaptureSnapshot();
        return new RichTextBufferSnapshot(spans, length);
    }

    public void Restore(RichTextBufferSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _core.RestoreSnapshot(snapshot.SpanArray, snapshot.Length);
    }

    public bool TryConsumeChange(out RichTextBufferChange change) => _core.TryConsumeChange(out change);
    public int FindParagraphStart(int position) => _core.FindParagraphStart(position);
    public int FindParagraphEndIncludingSeparator(int position) => _core.FindParagraphEndIncludingSeparator(position);
}

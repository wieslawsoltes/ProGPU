using System;
using System.Collections.Generic;
using ProGPU.Text;
using ProGPU.Vector;
using NeutralRichText = ProGPU.RichText;

namespace Microsoft.UI.Xaml.Documents;

/// <summary>
/// Run-oriented mutable storage for rich editing. Delegates coalescing, range edits,
/// snapshots, and paragraph scanning to the dependency-free <see cref="NeutralRichText.RichTextSpanBuffer{TSpan, TStyle, TAdapter}"/>.
/// </summary>
public sealed class RichTextBuffer
{
    private readonly struct WinUiSpanAdapter : NeutralRichText.IRichTextSpanAdapter<RichTextSpan, RichTextStyle>
    {
        public static string GetText(RichTextSpan span) => span.Text;
        public static RichTextStyle GetStyle(RichTextSpan span) => span.Style;
        public static RichTextSpan Create(string text, RichTextStyle style) => new(text, style);
    }

    private readonly NeutralRichText.RichTextSpanBuffer<RichTextSpan, RichTextStyle, WinUiSpanAdapter> _core = new();

    public RichTextBuffer()
    {
        _core.TextReplaced += change => TextReplaced?.Invoke(new RichTextBufferChange(
            change.Start,
            change.OldLength,
            change.NewLength,
            change.TextChanged,
            change.RequiresFullProjection));
    }

    internal event Action<RichTextBufferChange>? TextReplaced;

    public IReadOnlyList<RichTextSpan> Spans => _core.Spans;
    public int Length => _core.Length;
    public long Version => _core.Version;
    public char this[int index] => _core[index];

    public void Reset(IEnumerable<RichTextSpan> spans) => _core.Reset(spans);

    public void SetText(string? text, RichTextStyle style) => _core.SetText(text, style);

    public RichTextStyle GetStyleAt(int position, RichTextStyle fallback) =>
        _core.GetStyleAt(position, fallback);

    public void Insert(int position, string? text, RichTextStyle style) =>
        _core.Insert(position, text, style);

    public void Delete(int start, int length) => _core.Delete(start, length);

    public void SetStyle(int start, int length, Func<RichTextStyle, RichTextStyle> transform) =>
        _core.SetStyle(start, length, transform);

    public bool AllStyles(int start, int length, Func<RichTextStyle, bool> predicate) =>
        _core.AllStyles(start, length, predicate);

    public bool AnyStyle(int start, int length, Func<RichTextStyle, bool> predicate) =>
        _core.AnyStyle(start, length, predicate);

    public string GetText() => _core.GetText();

    public string GetText(int start, int length) => _core.GetText(start, length);

    /// <summary>Copies only the span descriptors intersecting a range; strings are shared.</summary>
    public RichTextSpan[] GetSpans(int start, int length) => _core.GetSpans(start, length);

    /// <summary>Replaces a range with styled spans in one linear, versioned transaction.</summary>
    public int Replace(int start, int length, IReadOnlyList<RichTextSpan> replacement) =>
        _core.Replace(start, length, replacement);

    public RichTextBufferSnapshot CreateSnapshot()
    {
        (RichTextSpan[] spans, int length) = _core.CaptureSnapshot();
        return new RichTextBufferSnapshot(spans, length);
    }

    public void Restore(RichTextBufferSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _core.RestoreSnapshot(snapshot.Spans, snapshot.Length);
    }

    internal bool TryConsumeChange(out RichTextBufferChange change)
    {
        if (!_core.TryConsumeChange(out NeutralRichText.RichTextBufferChange coreChange))
        {
            change = default;
            return false;
        }
        change = new RichTextBufferChange(
            coreChange.Start,
            coreChange.OldLength,
            coreChange.NewLength,
            coreChange.TextChanged,
            coreChange.RequiresFullProjection);
        return true;
    }

    internal int FindParagraphStart(int position) => _core.FindParagraphStart(position);

    internal int FindParagraphEndIncludingSeparator(int position) =>
        _core.FindParagraphEndIncludingSeparator(position);
}

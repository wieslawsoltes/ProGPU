using System.Text;

namespace ProGPU.RichText;

/// <summary>Zero-overhead compile-time adapter mapping a framework span type into <see cref="RichTextSpanBuffer{TSpan, TStyle, TAdapter}"/>.</summary>
public interface IRichTextSpanAdapter<TSpan, TStyle>
    where TStyle : IEquatable<TStyle>
{
    static abstract string GetText(TSpan span);
    static abstract TStyle GetStyle(TSpan span);
    static abstract TSpan Create(string text, TStyle style);
}

/// <summary>
/// Run-oriented mutable storage for rich editing parameterized by span and style types.
/// Inserts, deletes, formatting, and snapshots operate on styled spans without duplicating
/// coalescing or range-edit logic across UI layers.
/// </summary>
public sealed class RichTextSpanBuffer<TSpan, TStyle, TAdapter>
    where TStyle : IEquatable<TStyle>
    where TAdapter : struct, IRichTextSpanAdapter<TSpan, TStyle>
{
    public const int MaxCoalescedTextLength = 4096;

    private List<TSpan> _spans = new();
    private List<TSpan> _scratchSpans = new();
    private int _length;
    private long _version;
    private string? _cachedText;
    private RichTextBufferChange _pendingChange;
    private bool _hasPendingChange;

    public event Action<RichTextBufferChange>? TextReplaced;

    public IReadOnlyList<TSpan> Spans => _spans;
    public int Length => _length;
    public long Version => _version;

    public char this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_length) throw new ArgumentOutOfRangeException(nameof(index));
            Locate(index, allowEnd: false, out int spanIndex, out int offset);
            return TAdapter.GetText(_spans[spanIndex])[offset];
        }
    }

    public void Reset(IEnumerable<TSpan> spans)
    {
        ArgumentNullException.ThrowIfNull(spans);
        int oldLength = _length;
        _spans.Clear();
        _length = 0;
        foreach (TSpan span in spans)
        {
            string text = TAdapter.GetText(span);
            if (string.IsNullOrEmpty(text)) continue;
            AppendCoalesced(span);
            _length += text.Length;
        }
        RegisterChange(0, oldLength, _length, textChanged: true, requiresFullProjection: true);
        Changed();
    }

    public void SetText(string? text, TStyle style)
    {
        text ??= string.Empty;
        int oldLength = _length;
        _spans.Clear();
        _length = text.Length;
        if (text.Length > 0) _spans.Add(TAdapter.Create(text, style));
        RegisterChange(0, oldLength, _length, textChanged: true, requiresFullProjection: true);
        Changed();
    }

    public TStyle GetStyleAt(int position, TStyle fallback)
    {
        if (_spans.Count == 0) return fallback;
        int clamped = Math.Clamp(position, 0, _length);
        if (clamped == _length) return TAdapter.GetStyle(_spans[^1]);
        Locate(clamped, allowEnd: false, out int spanIndex, out _);
        return TAdapter.GetStyle(_spans[spanIndex]);
    }

    public void Insert(int position, string? text, TStyle style)
    {
        text ??= string.Empty;
        if (text.Length == 0) return;
        position = Math.Clamp(position, 0, _length);
        if (_spans.Count == 0 || position == _length)
        {
            AppendCoalesced(TAdapter.Create(text, style));
        }
        else
        {
            Locate(position, allowEnd: true, out int spanIndex, out int offset);
            TSpan current = _spans[spanIndex];
            string currentText = TAdapter.GetText(current);
            TStyle currentStyle = TAdapter.GetStyle(current);
            if (offset == 0)
            {
                _spans.Insert(spanIndex, TAdapter.Create(text, style));
            }
            else
            {
                _spans[spanIndex] = TAdapter.Create(currentText[..offset], currentStyle);
                _spans.Insert(spanIndex + 1, TAdapter.Create(text, style));
                if (offset < currentText.Length)
                {
                    _spans.Insert(spanIndex + 2, TAdapter.Create(currentText[offset..], currentStyle));
                }
            }
            CoalesceAround(Math.Max(0, spanIndex - 1));
        }
        _length += text.Length;
        RegisterChange(position, 0, text.Length, textChanged: true);
        Changed();
    }

    public void Delete(int start, int length)
    {
        start = Math.Clamp(start, 0, _length);
        length = Math.Clamp(length, 0, _length - start);
        if (length == 0) return;
        int end = start + length;
        List<TSpan> replacement = PrepareScratch(_spans.Count);
        int cursor = 0;
        for (int index = 0; index < _spans.Count; index++)
        {
            TSpan span = _spans[index];
            string spanText = TAdapter.GetText(span);
            TStyle spanStyle = TAdapter.GetStyle(span);
            int spanStart = cursor;
            int spanEnd = cursor + spanText.Length;
            if (spanEnd <= start || spanStart >= end)
            {
                AddCoalesced(replacement, span);
            }
            else
            {
                int keepBefore = Math.Max(0, start - spanStart);
                int keepAfterStart = Math.Clamp(end - spanStart, 0, spanText.Length);
                if (keepBefore > 0)
                    AddCoalesced(replacement, TAdapter.Create(spanText[..keepBefore], spanStyle));
                if (keepAfterStart < spanText.Length)
                    AddCoalesced(replacement, TAdapter.Create(spanText[keepAfterStart..], spanStyle));
            }
            cursor = spanEnd;
        }
        SwapInScratch(replacement);
        _length -= length;
        RegisterChange(start, length, 0, textChanged: true);
        Changed();
    }

    public void SetStyle(int start, int length, Func<TStyle, TStyle> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        start = Math.Clamp(start, 0, _length);
        length = Math.Clamp(length, 0, _length - start);
        if (length == 0) return;
        int end = start + length;
        List<TSpan> replacement = PrepareScratch(_spans.Count + 2);
        int cursor = 0;
        for (int index = 0; index < _spans.Count; index++)
        {
            TSpan span = _spans[index];
            string spanText = TAdapter.GetText(span);
            TStyle spanStyle = TAdapter.GetStyle(span);
            int spanStart = cursor;
            int spanEnd = cursor + spanText.Length;
            if (spanEnd <= start || spanStart >= end)
            {
                AddCoalesced(replacement, span);
            }
            else
            {
                int selectedStart = Math.Max(start, spanStart) - spanStart;
                int selectedEnd = Math.Min(end, spanEnd) - spanStart;
                if (selectedStart > 0)
                    AddCoalesced(replacement, TAdapter.Create(spanText[..selectedStart], spanStyle));
                AddCoalesced(replacement, TAdapter.Create(
                    spanText[selectedStart..selectedEnd],
                    transform(spanStyle)));
                if (selectedEnd < spanText.Length)
                    AddCoalesced(replacement, TAdapter.Create(spanText[selectedEnd..], spanStyle));
            }
            cursor = spanEnd;
        }
        SwapInScratch(replacement);
        RegisterChange(start, length, length, textChanged: false);
        Changed();
    }

    public bool AllStyles(int start, int length, Func<TStyle, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        start = Math.Clamp(start, 0, _length);
        length = Math.Clamp(length, 0, _length - start);
        if (length == 0) return false;
        int end = start + length;
        int cursor = 0;
        for (int index = 0; index < _spans.Count; index++)
        {
            TSpan span = _spans[index];
            int spanEnd = cursor + TAdapter.GetText(span).Length;
            if (spanEnd > start && cursor < end && !predicate(TAdapter.GetStyle(span))) return false;
            if (cursor >= end) break;
            cursor = spanEnd;
        }
        return true;
    }

    public bool AnyStyle(int start, int length, Func<TStyle, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        start = Math.Clamp(start, 0, _length);
        length = Math.Clamp(length, 0, _length - start);
        if (length == 0) return false;
        int end = start + length;
        int cursor = 0;
        for (int index = 0; index < _spans.Count; index++)
        {
            TSpan span = _spans[index];
            int spanEnd = cursor + TAdapter.GetText(span).Length;
            if (spanEnd > start && cursor < end && predicate(TAdapter.GetStyle(span))) return true;
            if (cursor >= end) break;
            cursor = spanEnd;
        }
        return false;
    }

    public string GetText()
    {
        if (_cachedText is not null) return _cachedText;
        if (_spans.Count == 0) return _cachedText = string.Empty;
        if (_spans.Count == 1) return _cachedText = TAdapter.GetText(_spans[0]);
        var builder = new StringBuilder(_length);
        for (int index = 0; index < _spans.Count; index++) builder.Append(TAdapter.GetText(_spans[index]));
        return _cachedText = builder.ToString();
    }

    public string GetText(int start, int length)
    {
        start = Math.Clamp(start, 0, _length);
        length = Math.Clamp(length, 0, _length - start);
        return length == 0 ? string.Empty : GetText().Substring(start, length);
    }

    /// <summary>Copies only the span descriptors intersecting a range; strings are shared.</summary>
    public TSpan[] GetSpans(int start, int length)
    {
        start = Math.Clamp(start, 0, _length);
        length = Math.Clamp(length, 0, _length - start);
        if (length == 0) return Array.Empty<TSpan>();

        int end = start + length;
        var result = new List<TSpan>();
        int cursor = 0;
        for (int index = 0; index < _spans.Count && cursor < end; index++)
        {
            TSpan span = _spans[index];
            string spanText = TAdapter.GetText(span);
            int spanEnd = cursor + spanText.Length;
            if (spanEnd > start)
            {
                int localStart = Math.Max(start, cursor) - cursor;
                int localEnd = Math.Min(end, spanEnd) - cursor;
                AddCoalesced(result, TAdapter.Create(spanText[localStart..localEnd], TAdapter.GetStyle(span)));
            }
            cursor = spanEnd;
        }
        return result.ToArray();
    }

    /// <summary>Replaces a range with styled spans in one linear, versioned transaction.</summary>
    public int Replace(int start, int length, IReadOnlyList<TSpan> replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        start = Math.Clamp(start, 0, _length);
        length = Math.Clamp(length, 0, _length - start);
        int end = start + length;
        int replacementLength = 0;
        for (int index = 0; index < replacement.Count; index++)
            replacementLength = checked(replacementLength + (TAdapter.GetText(replacement[index])?.Length ?? 0));

        List<TSpan> result = PrepareScratch(_spans.Count + replacement.Count + 2);
        int cursor = 0;
        bool inserted = false;
        for (int index = 0; index < _spans.Count; index++)
        {
            TSpan span = _spans[index];
            string spanText = TAdapter.GetText(span);
            TStyle spanStyle = TAdapter.GetStyle(span);
            int spanStart = cursor;
            int spanEnd = cursor + spanText.Length;
            if (spanEnd <= start)
            {
                AddCoalesced(result, span);
            }
            else
            {
                if (!inserted)
                {
                    if (spanStart < start)
                        AddCoalesced(result, TAdapter.Create(spanText[..(start - spanStart)], spanStyle));
                    AppendReplacement(result, replacement);
                    inserted = true;
                }

                if (spanStart >= end)
                {
                    AddCoalesced(result, span);
                }
                else if (spanEnd > end)
                {
                    AddCoalesced(result, TAdapter.Create(spanText[(end - spanStart)..], spanStyle));
                }
            }
            cursor = spanEnd;
        }

        if (!inserted) AppendReplacement(result, replacement);
        SwapInScratch(result);
        _length = checked(_length - length + replacementLength);
        RegisterChange(start, length, replacementLength, textChanged: true);
        Changed();
        return replacementLength;
    }

    public (TSpan[] Spans, int Length) CaptureSnapshot() => (_spans.ToArray(), _length);

    public void RestoreSnapshot(IReadOnlyList<TSpan> spans, int length)
    {
        ArgumentNullException.ThrowIfNull(spans);
        int oldLength = _length;
        _spans.Clear();
        _spans.AddRange(spans);
        _length = length;
        RegisterChange(0, oldLength, _length, textChanged: true, requiresFullProjection: true);
        Changed();
    }

    public bool TryConsumeChange(out RichTextBufferChange change)
    {
        change = _pendingChange;
        bool result = _hasPendingChange;
        _hasPendingChange = false;
        _pendingChange = default;
        return result;
    }

    public int FindParagraphStart(int position)
    {
        position = Math.Clamp(position, 0, _length);
        if (position == 0 || _spans.Count == 0) return 0;
        Locate(position == _length ? position - 1 : position, allowEnd: false, out int spanIndex, out int offset);
        int spanStart = 0;
        for (int index = 0; index < spanIndex; index++) spanStart += TAdapter.GetText(_spans[index]).Length;
        int searchOffset = position == _length ? offset : Math.Min(offset - 1, TAdapter.GetText(_spans[spanIndex]).Length - 1);
        for (int index = spanIndex; index >= 0; index--)
        {
            string text = TAdapter.GetText(_spans[index]);
            int local = index == spanIndex ? searchOffset : text.Length - 1;
            for (; local >= 0; local--)
            {
                if (text[local] is '\n' or '\r') return spanStart + local + 1;
            }
            if (index > 0) spanStart -= TAdapter.GetText(_spans[index - 1]).Length;
        }
        return 0;
    }

    public int FindParagraphEndIncludingSeparator(int position)
    {
        position = Math.Clamp(position, 0, _length);
        if (position == _length || _spans.Count == 0) return _length;
        Locate(position, allowEnd: false, out int spanIndex, out int offset);
        int spanStart = 0;
        for (int index = 0; index < spanIndex; index++) spanStart += TAdapter.GetText(_spans[index]).Length;
        for (int index = spanIndex; index < _spans.Count; index++)
        {
            string text = TAdapter.GetText(_spans[index]);
            int local = index == spanIndex ? offset : 0;
            for (; local < text.Length; local++)
            {
                char character = text[local];
                if (character is not ('\n' or '\r')) continue;
                int absolute = spanStart + local;
                if (character == '\r' && absolute + 1 < _length && this[absolute + 1] == '\n') return absolute + 2;
                return absolute + 1;
            }
            spanStart += text.Length;
        }
        return _length;
    }

    private void Locate(int position, bool allowEnd, out int spanIndex, out int offset)
    {
        int cursor = 0;
        for (int index = 0; index < _spans.Count; index++)
        {
            int next = cursor + TAdapter.GetText(_spans[index]).Length;
            if (position < next || (allowEnd && position == cursor))
            {
                spanIndex = index;
                offset = position - cursor;
                return;
            }
            cursor = next;
        }
        spanIndex = Math.Max(0, _spans.Count - 1);
        offset = _spans.Count == 0 ? 0 : TAdapter.GetText(_spans[^1]).Length;
    }

    private void AppendCoalesced(TSpan span) => AddCoalesced(_spans, span);

    private static void AppendReplacement(List<TSpan> destination, IReadOnlyList<TSpan> replacement)
    {
        for (int index = 0; index < replacement.Count; index++)
            AddCoalesced(destination, replacement[index]);
    }

    private static void AddCoalesced(List<TSpan> destination, TSpan span)
    {
        string text = TAdapter.GetText(span);
        if (string.IsNullOrEmpty(text)) return;
        TStyle style = TAdapter.GetStyle(span);
        if (destination.Count > 0 &&
            TAdapter.GetStyle(destination[^1]).Equals(style) &&
            TAdapter.GetText(destination[^1]).Length + text.Length <= MaxCoalescedTextLength)
        {
            TSpan previous = destination[^1];
            destination[^1] = TAdapter.Create(TAdapter.GetText(previous) + text, TAdapter.GetStyle(previous));
        }
        else
        {
            destination.Add(span);
        }
    }

    private void CoalesceAround(int start)
    {
        for (int index = Math.Clamp(start, 0, Math.Max(0, _spans.Count - 1)); index + 1 < _spans.Count;)
        {
            string leftText = TAdapter.GetText(_spans[index]);
            string rightText = TAdapter.GetText(_spans[index + 1]);
            TStyle leftStyle = TAdapter.GetStyle(_spans[index]);
            if (leftStyle.Equals(TAdapter.GetStyle(_spans[index + 1])) &&
                leftText.Length + rightText.Length <= MaxCoalescedTextLength)
            {
                _spans[index] = TAdapter.Create(leftText + rightText, leftStyle);
                _spans.RemoveAt(index + 1);
            }
            else
            {
                index++;
            }
        }
    }

    private List<TSpan> PrepareScratch(int capacity)
    {
        _scratchSpans.Clear();
        if (_scratchSpans.Capacity < capacity) _scratchSpans.Capacity = capacity;
        return _scratchSpans;
    }

    private void SwapInScratch(List<TSpan> replacement)
    {
        List<TSpan> previous = _spans;
        _spans = replacement;
        _scratchSpans = previous;
        _scratchSpans.Clear();
    }

    private void Changed()
    {
        _cachedText = null;
        _version++;
    }

    private void RegisterChange(
        int start,
        int oldLength,
        int newLength,
        bool textChanged,
        bool requiresFullProjection = false)
    {
        var change = new RichTextBufferChange(start, oldLength, newLength, textChanged, requiresFullProjection);
        if (textChanged) TextReplaced?.Invoke(change);
        if (_hasPendingChange)
        {
            _pendingChange = new RichTextBufferChange(
                Math.Min(_pendingChange.Start, start),
                _pendingChange.OldLength,
                _pendingChange.NewLength,
                _pendingChange.TextChanged || textChanged,
                RequiresFullProjection: true);
            return;
        }
        _pendingChange = change;
        _hasPendingChange = true;
    }
}

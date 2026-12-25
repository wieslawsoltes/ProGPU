using System.Collections.Generic;
using System.Numerics;
using Microsoft.Graphics.Canvas.Brushes;
using ProGPU.Text;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;

namespace Microsoft.Graphics.Canvas.Text;

public interface ICanvasTextRenderer
{
    void DrawGlyphRun(
        Vector2 point,
        CanvasFontFace fontFace,
        float fontSize,
        CanvasGlyph[] glyphs,
        bool isSideways,
        uint bidiLevel,
        object? brush,
        CanvasTextMeasuringMode measuringMode,
        string localeName,
        string textString,
        int[] clusterMapIndices,
        uint characterIndex,
        CanvasGlyphOrientation glyphOrientation);

    void DrawStrikethrough(
        Vector2 point,
        float strikethroughWidth,
        float strikethroughThickness,
        float strikethroughOffset,
        CanvasTextDirection textDirection,
        object? brush,
        CanvasTextMeasuringMode textMeasuringMode,
        string localeName,
        CanvasGlyphOrientation glyphOrientation);

    void DrawUnderline(
        Vector2 point,
        float underlineWidth,
        float underlineThickness,
        float underlineOffset,
        float runHeight,
        CanvasTextDirection textDirection,
        object? brush,
        CanvasTextMeasuringMode textMeasuringMode,
        string localeName,
        CanvasGlyphOrientation glyphOrientation);

    void DrawInlineObject(
        Vector2 point,
        ICanvasTextInlineObject inlineObject,
        bool isSideways,
        bool isRightToLeft,
        object? brush,
        CanvasGlyphOrientation glyphOrientation);

    float Dpi { get; }

    bool PixelSnappingDisabled { get; }

    Matrix3x2 Transform { get; }
}

/// <summary>
/// Cross-platform Win2D text layout with word wrapping, per-range formatting,
/// line/cluster metrics, hit-testing, caret positioning, and custom renderer playback.
/// </summary>
public sealed class CanvasTextLayout : ICanvasResourceCreator, IDisposable
{
    private sealed class CharFormat
    {
        public string FontFamily = "Segoe UI";
        public float FontSize = 20f;
        public FontWeight FontWeight = new() { Weight = 400 };
        public FontStyle FontStyle = FontStyle.Normal;
        public FontStretch FontStretch = FontStretch.Normal;
        public bool Underline;
        public bool Strikethrough;
        public object? Brush;
        public CanvasTypography? Typography;
        public string LocaleName = string.Empty;
        public ICanvasTextInlineObject? InlineObject;
        public float CharacterSpacingLeading;
        public float CharacterSpacingTrailing;
        public float CharacterSpacingMinimumAdvance;

        public CharFormat Clone() => (CharFormat)MemberwiseClone();
    }

    internal sealed class LaidOutLine
    {
        public int StartIndex;
        public int Length;
        public int TrailingWhitespace;
        public int TerminalNewline;
        public float X;
        public float Y;
        public float Width;
        public float WidthIncludingTrailingWhitespace;
        public float Height;
        public float Baseline;
        public bool IsTrimmed;
        public List<LaidOutRun> Runs = new();
    }

    internal sealed class LaidOutRun
    {
        public int StartIndex;
        public int Length;
        public float X;
        public float Y;
        public float BaselineY;
        public float Width;
        public float Height;
        public string Text = string.Empty;
        public string FontFamily = "Segoe UI";
        public float FontSize;
        public FontWeight FontWeight;
        public FontStyle FontStyle;
        public FontStretch FontStretch;
        public bool Underline;
        public bool Strikethrough;
        public object? Brush;
        public string LocaleName = string.Empty;
        public ICanvasTextInlineObject? InlineObject;
        public TtfFont Font = null!;
        public CanvasGlyph[] Glyphs = [];
        public int[] ClusterMap = [];
    }

    private readonly CanvasDevice _device;
    private readonly string _text;
    private readonly CanvasTextFormat _format;
    private readonly CharFormat[] _charFormats;
    private float _requestedWidth;
    private float _requestedHeight;
    private float _maximumBidiReorderingDepth = 1f;
    private bool _dirty = true;
    private bool _isDisposed;

    private readonly List<LaidOutLine> _lines = new();
    private CanvasLineMetrics[] _lineMetrics = [];
    private CanvasClusterMetrics[] _clusterMetrics = [];
    private float[] _charLefts = [];
    private float[] _charWidths = [];
    private int[] _charLineIndices = [];
    private Rect _layoutBounds;
    private Rect _drawBounds;

    public CanvasTextLayout(
        ICanvasResourceCreator resourceCreator,
        string textString,
        CanvasTextFormat textFormat,
        float requestedWidth,
        float requestedHeight)
    {
        ArgumentNullException.ThrowIfNull(resourceCreator);
        ArgumentNullException.ThrowIfNull(textString);
        ArgumentNullException.ThrowIfNull(textFormat);
        textFormat.ThrowIfDisposed();

        _device = resourceCreator.Device ??
            throw new ArgumentException(
                "The resource creator did not provide a CanvasDevice.",
                nameof(resourceCreator));
        if (_device.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(resourceCreator));
        }
        if (!float.IsFinite(requestedWidth) || requestedWidth < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedWidth));
        }
        if (!float.IsFinite(requestedHeight) || requestedHeight < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedHeight));
        }

        _text = textString;
        _format = textFormat.Clone();
        _requestedWidth = requestedWidth;
        _requestedHeight = requestedHeight;
        _charFormats = new CharFormat[_text.Length];
        for (int i = 0; i < _charFormats.Length; i++)
        {
            _charFormats[i] = new CharFormat
            {
                FontFamily = _format.FontFamily,
                FontSize = _format.FontSize,
                FontWeight = _format.FontWeight,
                FontStyle = _format.FontStyle,
                FontStretch = _format.FontStretch,
                LocaleName = _format.LocaleName
            };
        }
    }

    public CanvasDevice Device
    {
        get { ThrowIfDisposed(); return _device; }
    }

    public string Text
    {
        get { ThrowIfDisposed(); return _text; }
    }

    public string DefaultFontFamily
    {
        get { ThrowIfDisposed(); return _format.FontFamily; }
    }

    public float DefaultFontSize
    {
        get { ThrowIfDisposed(); return _format.FontSize; }
    }

    public FontWeight DefaultFontWeight
    {
        get { ThrowIfDisposed(); return _format.FontWeight; }
    }

    public FontStyle DefaultFontStyle
    {
        get { ThrowIfDisposed(); return _format.FontStyle; }
    }

    public FontStretch DefaultFontStretch
    {
        get { ThrowIfDisposed(); return _format.FontStretch; }
    }

    public string DefaultLocaleName
    {
        get { ThrowIfDisposed(); return _format.LocaleName; }
    }

    public Size RequestedSize
    {
        get
        {
            ThrowIfDisposed();
            return new Size(_requestedWidth, _requestedHeight);
        }
        set
        {
            ThrowIfDisposed();
            if (!double.IsFinite(value.Width) || value.Width < 0d ||
                !double.IsFinite(value.Height) || value.Height < 0d)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _requestedWidth = (float)value.Width;
            _requestedHeight = (float)value.Height;
            _dirty = true;
        }
    }

    public CanvasHorizontalAlignment HorizontalAlignment
    {
        get { ThrowIfDisposed(); return _format.HorizontalAlignment; }
        set { ThrowIfDisposed(); _format.HorizontalAlignment = value; _dirty = true; }
    }

    public CanvasVerticalAlignment VerticalAlignment
    {
        get { ThrowIfDisposed(); return _format.VerticalAlignment; }
        set { ThrowIfDisposed(); _format.VerticalAlignment = value; _dirty = true; }
    }

    public CanvasWordWrapping WordWrapping
    {
        get { ThrowIfDisposed(); return _format.WordWrapping; }
        set { ThrowIfDisposed(); _format.WordWrapping = value; _dirty = true; }
    }

    public CanvasTextDirection Direction
    {
        get { ThrowIfDisposed(); return _format.Direction; }
        set { ThrowIfDisposed(); _format.Direction = value; _dirty = true; }
    }

    public CanvasDrawTextOptions Options
    {
        get { ThrowIfDisposed(); return _format.Options; }
        set { ThrowIfDisposed(); _format.Options = value; }
    }

    public float LineSpacing
    {
        get { ThrowIfDisposed(); return _format.LineSpacing; }
        set { ThrowIfDisposed(); _format.LineSpacing = value; _dirty = true; }
    }

    public float LineSpacingBaseline
    {
        get { ThrowIfDisposed(); return _format.LineSpacingBaseline; }
        set { ThrowIfDisposed(); _format.LineSpacingBaseline = value; _dirty = true; }
    }

    public CanvasLineSpacingMode LineSpacingMode
    {
        get { ThrowIfDisposed(); return _format.LineSpacingMode; }
        set { ThrowIfDisposed(); _format.LineSpacingMode = value; _dirty = true; }
    }

    public CanvasOpticalAlignment OpticalAlignment
    {
        get { ThrowIfDisposed(); return _format.OpticalAlignment; }
        set { ThrowIfDisposed(); _format.OpticalAlignment = value; _dirty = true; }
    }

    public float IncrementalTabStop
    {
        get { ThrowIfDisposed(); return _format.IncrementalTabStop; }
        set { ThrowIfDisposed(); _format.IncrementalTabStop = value; _dirty = true; }
    }

    public CanvasTextTrimmingGranularity TrimmingGranularity
    {
        get { ThrowIfDisposed(); return _format.TrimmingGranularity; }
        set { ThrowIfDisposed(); _format.TrimmingGranularity = value; _dirty = true; }
    }

    public string TrimmingDelimiter
    {
        get { ThrowIfDisposed(); return _format.TrimmingDelimiter; }
        set { ThrowIfDisposed(); _format.TrimmingDelimiter = value; _dirty = true; }
    }

    public int TrimmingDelimiterCount
    {
        get { ThrowIfDisposed(); return _format.TrimmingDelimiterCount; }
        set { ThrowIfDisposed(); _format.TrimmingDelimiterCount = value; _dirty = true; }
    }

    public CanvasTextTrimmingSign TrimmingSign
    {
        get { ThrowIfDisposed(); return _format.TrimmingSign; }
        set { ThrowIfDisposed(); _format.TrimmingSign = value; _dirty = true; }
    }

    public ICanvasTextInlineObject? CustomTrimmingSign
    {
        get { ThrowIfDisposed(); return _format.CustomTrimmingSign; }
        set { ThrowIfDisposed(); _format.CustomTrimmingSign = value; _dirty = true; }
    }

    public bool LastLineWrapping
    {
        get { ThrowIfDisposed(); return _format.LastLineWrapping; }
        set { ThrowIfDisposed(); _format.LastLineWrapping = value; _dirty = true; }
    }

    public int LineCount
    {
        get
        {
            EnsureLayout();
            return _lines.Count;
        }
    }

    public int MaximumBidiReorderingDepth
    {
        get
        {
            EnsureLayout();
            return (int)_maximumBidiReorderingDepth;
        }
    }

    public Rect LayoutBounds
    {
        get
        {
            EnsureLayout();
            return _layoutBounds;
        }
    }

    public Rect LayoutBoundsIncludingTrailingWhitespace
    {
        get
        {
            EnsureLayout();
            if (_lines.Count == 0)
            {
                return _layoutBounds;
            }
            float maxWidth = 0f;
            for (int i = 0; i < _lines.Count; i++)
            {
                maxWidth = MathF.Max(maxWidth, _lines[i].WidthIncludingTrailingWhitespace);
            }
            return new Rect(_layoutBounds.X, _layoutBounds.Y, maxWidth, _layoutBounds.Height);
        }
    }

    public Rect DrawBounds
    {
        get
        {
            EnsureLayout();
            return _drawBounds;
        }
    }

    public CanvasLineMetrics[] LineMetrics
    {
        get
        {
            EnsureLayout();
            return (CanvasLineMetrics[])_lineMetrics.Clone();
        }
    }

    public CanvasClusterMetrics[] ClusterMetrics
    {
        get
        {
            EnsureLayout();
            return (CanvasClusterMetrics[])_clusterMetrics.Clone();
        }
    }

    public void SetFontFamily(int characterIndex, int characterCount, string fontFamily)
    {
        ApplyRange(characterIndex, characterCount, f => f.FontFamily = fontFamily ?? string.Empty);
    }

    public string GetFontFamily(int characterIndex) => GetCharFormat(characterIndex).FontFamily;

    public void SetFontSize(int characterIndex, int characterCount, float fontSize)
    {
        if (!float.IsFinite(fontSize) || fontSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        }
        ApplyRange(characterIndex, characterCount, f => f.FontSize = fontSize);
    }

    public float GetFontSize(int characterIndex) => GetCharFormat(characterIndex).FontSize;

    public void SetFontWeight(int characterIndex, int characterCount, FontWeight fontWeight)
    {
        if (fontWeight.Weight < 1 || fontWeight.Weight > 999)
        {
            throw new ArgumentOutOfRangeException(nameof(fontWeight));
        }
        ApplyRange(characterIndex, characterCount, f => f.FontWeight = fontWeight);
    }

    public FontWeight GetFontWeight(int characterIndex) => GetCharFormat(characterIndex).FontWeight;

    public void SetFontStyle(int characterIndex, int characterCount, FontStyle fontStyle)
    {
        if (!Enum.IsDefined(fontStyle))
        {
            throw new ArgumentOutOfRangeException(nameof(fontStyle));
        }
        ApplyRange(characterIndex, characterCount, f => f.FontStyle = fontStyle);
    }

    public FontStyle GetFontStyle(int characterIndex) => GetCharFormat(characterIndex).FontStyle;

    public void SetFontStretch(int characterIndex, int characterCount, FontStretch fontStretch)
    {
        if (!Enum.IsDefined(fontStretch))
        {
            throw new ArgumentOutOfRangeException(nameof(fontStretch));
        }
        ApplyRange(characterIndex, characterCount, f => f.FontStretch = fontStretch);
    }

    public FontStretch GetFontStretch(int characterIndex) => GetCharFormat(characterIndex).FontStretch;

    public void SetUnderline(int characterIndex, int characterCount, bool hasUnderline) =>
        ApplyRange(characterIndex, characterCount, f => f.Underline = hasUnderline);

    public bool GetUnderline(int characterIndex) => GetCharFormat(characterIndex).Underline;

    public void SetStrikethrough(int characterIndex, int characterCount, bool hasStrikethrough) =>
        ApplyRange(characterIndex, characterCount, f => f.Strikethrough = hasStrikethrough);

    public bool GetStrikethrough(int characterIndex) => GetCharFormat(characterIndex).Strikethrough;

    public void SetBrush(int characterIndex, int characterCount, ICanvasBrush? brush) =>
        ApplyRange(characterIndex, characterCount, f => f.Brush = brush);

    public void SetColor(int characterIndex, int characterCount, Color color) =>
        ApplyRange(characterIndex, characterCount, f => f.Brush = color);

    public ICanvasBrush? GetBrush(int characterIndex) =>
        GetCharFormat(characterIndex).Brush as ICanvasBrush;

    public object? GetCustomBrush(int characterIndex) => GetCharFormat(characterIndex).Brush;

    public void SetCustomBrush(int characterIndex, int characterCount, object? brush) =>
        ApplyRange(characterIndex, characterCount, f => f.Brush = brush);

    public void SetTypography(int characterIndex, int characterCount, CanvasTypography? typography) =>
        ApplyRange(characterIndex, characterCount, f => f.Typography = typography);

    public CanvasTypography? GetTypography(int characterIndex) => GetCharFormat(characterIndex).Typography;

    public void SetLocaleName(int characterIndex, int characterCount, string localeName) =>
        ApplyRange(characterIndex, characterCount, f => f.LocaleName = localeName ?? string.Empty);

    public string GetLocaleName(int characterIndex) => GetCharFormat(characterIndex).LocaleName;

    public void SetInlineObject(int characterIndex, int characterCount, ICanvasTextInlineObject? inlineObject) =>
        ApplyRange(characterIndex, characterCount, f => f.InlineObject = inlineObject);

    public ICanvasTextInlineObject? GetInlineObject(int characterIndex) => GetCharFormat(characterIndex).InlineObject;

    public void SetCharacterSpacing(
        int characterIndex,
        int characterCount,
        float leadingSpacing,
        float trailingSpacing,
        float minimumAdvance)
    {
        if (!float.IsFinite(leadingSpacing) || !float.IsFinite(trailingSpacing) || !float.IsFinite(minimumAdvance))
        {
            throw new ArgumentOutOfRangeException(nameof(leadingSpacing));
        }
        ApplyRange(characterIndex, characterCount, f =>
        {
            f.CharacterSpacingLeading = leadingSpacing;
            f.CharacterSpacingTrailing = trailingSpacing;
            f.CharacterSpacingMinimumAdvance = minimumAdvance;
        });
    }

    public float GetMinimumLineLength()
    {
        EnsureLayout();
        float maxWord = 0f;
        float currentWord = 0f;
        for (int i = 0; i < _text.Length; i++)
        {
            if (char.IsWhiteSpace(_text[i]))
            {
                maxWord = MathF.Max(maxWord, currentWord);
                currentWord = 0f;
            }
            else
            {
                currentWord += _charWidths[i];
            }
        }
        return MathF.Max(maxWord, currentWord);
    }

    public bool HitTest(Vector2 point) => HitTest(point.X, point.Y, out _, out _);

    public bool HitTest(float x, float y) => HitTest(x, y, out _, out _);

    public bool HitTest(Vector2 point, out CanvasTextLayoutRegion textLayoutRegion) =>
        HitTest(point.X, point.Y, out textLayoutRegion, out _);

    public bool HitTest(float x, float y, out CanvasTextLayoutRegion textLayoutRegion) =>
        HitTest(x, y, out textLayoutRegion, out _);

    public bool HitTest(
        float x,
        float y,
        out CanvasTextLayoutRegion textLayoutRegion,
        out bool isTrailingSide)
    {
        EnsureLayout();
        if (!float.IsFinite(x) || !float.IsFinite(y))
        {
            throw new ArgumentOutOfRangeException(nameof(x));
        }

        if (_lines.Count == 0 || _text.Length == 0)
        {
            textLayoutRegion = new CanvasTextLayoutRegion
            {
                CharacterIndex = 0,
                CharacterCount = 0,
                LayoutBounds = _layoutBounds
            };
            isTrailingSide = false;
            return false;
        }

        int lineIndex = 0;
        bool insideY = false;
        for (int i = 0; i < _lines.Count; i++)
        {
            LaidOutLine line = _lines[i];
            if (y < line.Y)
            {
                lineIndex = i;
                break;
            }
            if (y <= line.Y + line.Height)
            {
                lineIndex = i;
                insideY = true;
                break;
            }
            lineIndex = i;
        }

        LaidOutLine targetLine = _lines[lineIndex];
        int end = targetLine.StartIndex + targetLine.Length;
        int hitChar = targetLine.StartIndex;
        bool insideX = x >= targetLine.X && x <= targetLine.X + targetLine.Width;
        isTrailingSide = false;

        for (int idx = targetLine.StartIndex; idx < end; idx++)
        {
            float left = _charLefts[idx];
            float width = _charWidths[idx];
            if (x < left + width)
            {
                hitChar = idx;
                isTrailingSide = x >= left + width * 0.5f;
                break;
            }
            hitChar = idx;
            isTrailingSide = true;
        }

        float charLeft = hitChar < _charLefts.Length ? _charLefts[hitChar] : targetLine.X;
        float charWidth = hitChar < _charWidths.Length ? _charWidths[hitChar] : 0f;
        textLayoutRegion = new CanvasTextLayoutRegion
        {
            CharacterIndex = hitChar,
            CharacterCount = hitChar < _text.Length ? 1 : 0,
            LayoutBounds = new Rect(charLeft, targetLine.Y, charWidth, targetLine.Height)
        };
        return insideX && insideY;
    }

    public Vector2 GetCaretPosition(int characterIndex, bool trailingSideOfCharacter) =>
        GetCaretPosition(characterIndex, trailingSideOfCharacter, out _);

    public Vector2 GetCaretPosition(
        int characterIndex,
        bool trailingSideOfCharacter,
        out CanvasTextLayoutRegion textLayoutRegion)
    {
        EnsureLayout();
        if (characterIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(characterIndex));
        }

        if (_text.Length == 0 || _lines.Count == 0)
        {
            textLayoutRegion = new CanvasTextLayoutRegion
            {
                CharacterIndex = 0,
                CharacterCount = 0,
                LayoutBounds = _layoutBounds
            };
            return new Vector2((float)_layoutBounds.X, (float)_layoutBounds.Y);
        }

        int clamped = Math.Min(characterIndex, _text.Length - 1);
        int lineIdx = _charLineIndices[clamped];
        LaidOutLine line = _lines[lineIdx];
        float left = _charLefts[clamped];
        float width = _charWidths[clamped];
        bool trailing = trailingSideOfCharacter || characterIndex >= _text.Length;

        textLayoutRegion = new CanvasTextLayoutRegion
        {
            CharacterIndex = clamped,
            CharacterCount = 1,
            LayoutBounds = new Rect(left, line.Y, width, line.Height)
        };
        return new Vector2(trailing ? left + width : left, line.Y);
    }

    public CanvasTextLayoutRegion[] GetCharacterRegions(int characterIndex, int characterCount)
    {
        EnsureLayout();
        if (characterIndex < 0 || characterCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(characterIndex));
        }
        if (characterCount == 0 || _text.Length == 0 || characterIndex >= _text.Length)
        {
            return [];
        }

        int end = Math.Min(_text.Length, characterIndex + characterCount);
        var regions = new List<CanvasTextLayoutRegion>();
        int idx = characterIndex;
        while (idx < end)
        {
            int lineIdx = _charLineIndices[idx];
            LaidOutLine line = _lines[lineIdx];
            int runStart = idx;
            float left = _charLefts[idx];
            float right = left + _charWidths[idx];
            idx++;
            while (idx < end && _charLineIndices[idx] == lineIdx)
            {
                right = MathF.Max(right, _charLefts[idx] + _charWidths[idx]);
                idx++;
            }
            regions.Add(new CanvasTextLayoutRegion
            {
                CharacterIndex = runStart,
                CharacterCount = idx - runStart,
                LayoutBounds = new Rect(left, line.Y, MathF.Max(0f, right - left), line.Height)
            });
        }
        return regions.ToArray();
    }

    public void DrawToTextRenderer(ICanvasTextRenderer textRenderer, Vector2 position) =>
        DrawToTextRenderer(textRenderer, position.X, position.Y);

    public void DrawToTextRenderer(ICanvasTextRenderer textRenderer, float x, float y)
    {
        EnsureLayout();
        ArgumentNullException.ThrowIfNull(textRenderer);
        if (!float.IsFinite(x) || !float.IsFinite(y))
        {
            throw new ArgumentOutOfRangeException(nameof(x));
        }

        bool isRtl = _format.Direction is
            CanvasTextDirection.RightToLeftThenTopToBottom or
            CanvasTextDirection.RightToLeftThenBottomToTop;
        bool isSideways = _format.Direction is
            CanvasTextDirection.TopToBottomThenLeftToRight or
            CanvasTextDirection.TopToBottomThenRightToLeft or
            CanvasTextDirection.BottomToTopThenLeftToRight or
            CanvasTextDirection.BottomToTopThenRightToLeft;

        for (int lineIdx = 0; lineIdx < _lines.Count; lineIdx++)
        {
            LaidOutLine line = _lines[lineIdx];
            for (int runIdx = 0; runIdx < line.Runs.Count; runIdx++)
            {
                LaidOutRun run = line.Runs[runIdx];
                Vector2 runOrigin = new(x + run.X, y + run.BaselineY);
                if (run.InlineObject is not null)
                {
                    textRenderer.DrawInlineObject(
                        new Vector2(x + run.X, y + run.Y),
                        run.InlineObject,
                        isSideways,
                        isRtl,
                        run.Brush,
                        CanvasGlyphOrientation.Upright);
                    continue;
                }

                using var face = new CanvasFontFace(
                    run.Font,
                    run.FontFamily,
                    run.FontStyle.ToString(),
                    run.FontWeight,
                    run.FontStyle,
                    run.FontStretch);

                textRenderer.DrawGlyphRun(
                    runOrigin,
                    face,
                    run.FontSize,
                    run.Glyphs,
                    isSideways,
                    isRtl ? 1U : 0U,
                    run.Brush,
                    CanvasTextMeasuringMode.Natural,
                    run.LocaleName,
                    run.Text,
                    run.ClusterMap,
                    (uint)run.StartIndex,
                    CanvasGlyphOrientation.Upright);

                if (run.Underline)
                {
                    textRenderer.DrawUnderline(
                        runOrigin,
                        run.Width,
                        face.UnderlineThickness * run.FontSize,
                        -face.UnderlinePosition * run.FontSize,
                        run.Height,
                        _format.Direction,
                        run.Brush,
                        CanvasTextMeasuringMode.Natural,
                        run.LocaleName,
                        CanvasGlyphOrientation.Upright);
                }

                if (run.Strikethrough)
                {
                    textRenderer.DrawStrikethrough(
                        runOrigin,
                        run.Width,
                        face.StrikethroughThickness * run.FontSize,
                        -face.StrikethroughPosition * run.FontSize,
                        _format.Direction,
                        run.Brush,
                        CanvasTextMeasuringMode.Natural,
                        run.LocaleName,
                        CanvasGlyphOrientation.Upright);
                }
            }
        }
    }

    internal IReadOnlyList<LaidOutLine> GetLinesInternal()
    {
        EnsureLayout();
        return _lines;
    }

    internal CanvasTextFormat FormatInternal => _format;

    public void Dispose()
    {
        _isDisposed = true;
        _format.Dispose();
        GC.SuppressFinalize(this);
    }

    private void ApplyRange(int characterIndex, int characterCount, Action<CharFormat> apply)
    {
        ThrowIfDisposed();
        if (characterIndex < 0 || characterCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(characterIndex));
        }
        int end = Math.Min(_charFormats.Length, characterIndex + characterCount);
        for (int i = characterIndex; i < end; i++)
        {
            apply(_charFormats[i]);
        }
        _dirty = true;
    }

    private CharFormat GetCharFormat(int characterIndex)
    {
        ThrowIfDisposed();
        if (_charFormats.Length == 0)
        {
            return new CharFormat
            {
                FontFamily = _format.FontFamily,
                FontSize = _format.FontSize,
                FontWeight = _format.FontWeight,
                FontStyle = _format.FontStyle,
                FontStretch = _format.FontStretch,
                LocaleName = _format.LocaleName
            };
        }
        int clamped = Math.Clamp(characterIndex, 0, _charFormats.Length - 1);
        return _charFormats[clamped];
    }

    private void EnsureLayout()
    {
        ThrowIfDisposed();
        if (!_dirty)
        {
            return;
        }

        _lines.Clear();
        int len = _text.Length;
        _charLefts = new float[len];
        _charWidths = new float[len];
        _charLineIndices = new int[len];

        var charFonts = new TtfFont[len];
        var charGlyphs = new ushort[len];
        var clusterList = new List<CanvasClusterMetrics>(len);

        for (int i = 0; i < len; i++)
        {
            CharFormat cf = _charFormats[i];
            TtfFont font = CanvasFontSet.ResolveFont(cf.FontFamily, cf.FontWeight, cf.FontStyle);
            charFonts[i] = font;
            char ch = _text[i];

            float width;
            CanvasClusterProperties props = CanvasClusterProperties.None;
            if (cf.InlineObject is not null)
            {
                width = (float)cf.InlineObject.Size.Width;
                charGlyphs[i] = 0;
            }
            else if (ch is '\r' or '\n')
            {
                width = 0f;
                props |= CanvasClusterProperties.Newline | CanvasClusterProperties.Whitespace;
                charGlyphs[i] = 0;
            }
            else if (ch == '\t')
            {
                float tabStop = _format.IncrementalTabStop > 0f
                    ? _format.IncrementalTabStop
                    : cf.FontSize * 2f;
                width = tabStop;
                props |= CanvasClusterProperties.Whitespace | CanvasClusterProperties.CanWrapLineAfter;
                charGlyphs[i] = font.GetGlyphIndex(' ');
            }
            else
            {
                ushort glyph = font.GetGlyphIndex((uint)ch);
                charGlyphs[i] = glyph;
                width = font.GetAdvanceWidth(glyph, cf.FontSize);
                if (width <= 0f)
                {
                    width = cf.FontSize * 0.5f;
                }
                width += cf.CharacterSpacingLeading + cf.CharacterSpacingTrailing;
                if (width < cf.CharacterSpacingMinimumAdvance)
                {
                    width = cf.CharacterSpacingMinimumAdvance;
                }
                if (char.IsWhiteSpace(ch))
                {
                    props |= CanvasClusterProperties.Whitespace | CanvasClusterProperties.CanWrapLineAfter;
                }
                else if (ch == '\u00AD')
                {
                    props |= CanvasClusterProperties.SoftHyphen | CanvasClusterProperties.CanWrapLineAfter;
                }
            }

            _charWidths[i] = MathF.Max(0f, width);
            clusterList.Add(new CanvasClusterMetrics
            {
                CharacterCount = 1,
                Width = _charWidths[i],
                Properties = props
            });
        }
        _clusterMetrics = clusterList.ToArray();

        // Line breaking
        bool allowWrap = _format.WordWrapping != CanvasWordWrapping.NoWrap && _requestedWidth > 0f;
        int pos = 0;
        if (len == 0)
        {
            TtfFont defaultFont = CanvasFontSet.ResolveFont(_format.FontFamily, _format.FontWeight, _format.FontStyle);
            (float lh, float bl) = ComputeLineHeightAndBaseline(defaultFont, _format.FontSize);
            _lines.Add(new LaidOutLine
            {
                StartIndex = 0,
                Length = 0,
                Height = lh,
                Baseline = bl
            });
        }
        else
        {
            while (pos < len)
            {
                int lineStart = pos;
                int lastBreakOpportunity = -1;
                float accumWidth = 0f;
                int terminalNewline = 0;

                while (pos < len)
                {
                    char ch = _text[pos];
                    if (ch == '\r')
                    {
                        terminalNewline = (pos + 1 < len && _text[pos + 1] == '\n') ? 2 : 1;
                        pos += terminalNewline;
                        break;
                    }
                    if (ch == '\n')
                    {
                        terminalNewline = 1;
                        pos++;
                        break;
                    }

                    float cw = _charWidths[pos];
                    if (allowWrap && pos > lineStart && accumWidth + cw > _requestedWidth)
                    {
                        if (_format.WordWrapping != CanvasWordWrapping.Character &&
                            lastBreakOpportunity > lineStart)
                        {
                            pos = lastBreakOpportunity;
                        }
                        break;
                    }

                    accumWidth += cw;
                    pos++;
                    if (char.IsWhiteSpace(ch) || ch == '-')
                    {
                        lastBreakOpportunity = pos;
                    }
                }

                int lineEnd = pos;
                int contentEnd = lineEnd - terminalNewline;
                int trailingWs = 0;
                while (contentEnd - trailingWs > lineStart &&
                       char.IsWhiteSpace(_text[contentEnd - trailingWs - 1]))
                {
                    trailingWs++;
                }

                bool isTrimmed = false;
                if (_format.TrimmingGranularity != CanvasTextTrimmingGranularity.None &&
                    _requestedWidth > 0f)
                {
                    float visibleWidth = 0f;
                    for (int k = lineStart; k < contentEnd - trailingWs; k++)
                    {
                        visibleWidth += _charWidths[k];
                    }
                    if (visibleWidth > _requestedWidth)
                    {
                        isTrimmed = true;
                    }
                }

                float maxLineHeight = 0f;
                float maxBaseline = 0f;
                if (lineEnd == lineStart)
                {
                    TtfFont defaultFont = CanvasFontSet.ResolveFont(_format.FontFamily, _format.FontWeight, _format.FontStyle);
                    (maxLineHeight, maxBaseline) = ComputeLineHeightAndBaseline(defaultFont, _format.FontSize);
                }
                else
                {
                    for (int k = lineStart; k < lineEnd; k++)
                    {
                        CharFormat cf = _charFormats[k];
                        float h;
                        float bl;
                        if (cf.InlineObject is not null)
                        {
                            h = (float)cf.InlineObject.Size.Height;
                            bl = cf.InlineObject.Baseline;
                        }
                        else
                        {
                            (h, bl) = ComputeLineHeightAndBaseline(charFonts[k], cf.FontSize);
                        }
                        if (h > maxLineHeight) maxLineHeight = h;
                        if (bl > maxBaseline) maxBaseline = bl;
                    }
                }

                float trimmedWidth = 0f;
                for (int k = lineStart; k < contentEnd - trailingWs; k++)
                {
                    trimmedWidth += _charWidths[k];
                }
                float fullWidth = trimmedWidth;
                for (int k = contentEnd - trailingWs; k < contentEnd; k++)
                {
                    fullWidth += _charWidths[k];
                }

                _lines.Add(new LaidOutLine
                {
                    StartIndex = lineStart,
                    Length = lineEnd - lineStart,
                    TrailingWhitespace = trailingWs,
                    TerminalNewline = terminalNewline,
                    Width = trimmedWidth,
                    WidthIncludingTrailingWhitespace = fullWidth,
                    Height = maxLineHeight,
                    Baseline = maxBaseline,
                    IsTrimmed = isTrimmed
                });
            }
        }

        // Compute vertical alignment offset
        float totalHeight = 0f;
        for (int i = 0; i < _lines.Count; i++)
        {
            totalHeight += _lines[i].Height;
        }
        float startY = _format.VerticalAlignment switch
        {
            CanvasVerticalAlignment.Center when _requestedHeight > 0f => (_requestedHeight - totalHeight) * 0.5f,
            CanvasVerticalAlignment.Bottom when _requestedHeight > 0f => _requestedHeight - totalHeight,
            _ => 0f
        };

        // Position lines, characters, and runs
        float curY = startY;
        float minX = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        _lineMetrics = new CanvasLineMetrics[_lines.Count];

        for (int lineIdx = 0; lineIdx < _lines.Count; lineIdx++)
        {
            LaidOutLine line = _lines[lineIdx];
            float lineX = _format.HorizontalAlignment switch
            {
                CanvasHorizontalAlignment.Center when _requestedWidth > 0f => (_requestedWidth - line.Width) * 0.5f,
                CanvasHorizontalAlignment.Right when _requestedWidth > 0f => _requestedWidth - line.Width,
                _ => 0f
            };
            line.X = lineX;
            line.Y = curY;

            float curX = lineX;
            int lineEnd = line.StartIndex + line.Length;
            for (int idx = line.StartIndex; idx < lineEnd; idx++)
            {
                _charLefts[idx] = curX;
                _charLineIndices[idx] = lineIdx;
                curX += _charWidths[idx];
            }

            // Group contiguous chars with identical format into runs
            int runStart = line.StartIndex;
            int contentEnd = lineEnd - line.TerminalNewline;
            while (runStart < contentEnd)
            {
                CharFormat baseFmt = _charFormats[runStart];
                int runEnd = runStart + 1;
                if (baseFmt.InlineObject is null)
                {
                    while (runEnd < contentEnd && SameRunFormat(baseFmt, _charFormats[runEnd]))
                    {
                        runEnd++;
                    }
                }

                int runLen = runEnd - runStart;
                var glyphs = new CanvasGlyph[runLen];
                var clusterMap = new int[runLen];
                float runWidth = 0f;
                for (int r = 0; r < runLen; r++)
                {
                    int ci = runStart + r;
                    glyphs[r] = new CanvasGlyph
                    {
                        Index = charGlyphs[ci],
                        Advance = _charWidths[ci],
                        AdvanceOffset = 0f,
                        AscenderOffset = 0f
                    };
                    clusterMap[r] = r;
                    runWidth += _charWidths[ci];
                }

                line.Runs.Add(new LaidOutRun
                {
                    StartIndex = runStart,
                    Length = runLen,
                    X = _charLefts[runStart],
                    Y = line.Y,
                    BaselineY = line.Y + line.Baseline,
                    Width = runWidth,
                    Height = line.Height,
                    Text = _text.Substring(runStart, runLen),
                    FontFamily = baseFmt.FontFamily,
                    FontSize = baseFmt.FontSize,
                    FontWeight = baseFmt.FontWeight,
                    FontStyle = baseFmt.FontStyle,
                    FontStretch = baseFmt.FontStretch,
                    Underline = baseFmt.Underline,
                    Strikethrough = baseFmt.Strikethrough,
                    Brush = baseFmt.Brush,
                    LocaleName = baseFmt.LocaleName,
                    InlineObject = baseFmt.InlineObject,
                    Font = charFonts[runStart],
                    Glyphs = glyphs,
                    ClusterMap = clusterMap
                });

                runStart = runEnd;
            }

            if (line.Width > 0f || _lines.Count == 1)
            {
                minX = MathF.Min(minX, lineX);
                maxX = MathF.Max(maxX, lineX + line.Width);
            }

            _lineMetrics[lineIdx] = new CanvasLineMetrics
            {
                CharacterCount = line.Length,
                TrailingWhitespaceCount = line.TrailingWhitespace,
                TerminalNewlineCount = line.TerminalNewline,
                Height = line.Height,
                Baseline = line.Baseline,
                IsTrimmed = line.IsTrimmed,
                LeadingWhitespaceBefore = 0f,
                LeadingWhitespaceAfter = 0f
            };
            curY += line.Height;
        }

        if (!float.IsFinite(minX))
        {
            minX = 0f;
            maxX = 0f;
        }

        _layoutBounds = new Rect(minX, startY, MathF.Max(0f, maxX - minX), MathF.Max(0f, totalHeight));
        _drawBounds = _layoutBounds;
        _maximumBidiReorderingDepth = _format.Direction is
            CanvasTextDirection.RightToLeftThenTopToBottom or
            CanvasTextDirection.RightToLeftThenBottomToTop ? 2f : 1f;
        _dirty = false;
    }

    private (float Height, float Baseline) ComputeLineHeightAndBaseline(TtfFont font, float fontSize)
    {
        float upem = font.UnitsPerEm > 0 ? font.UnitsPerEm : 1000f;
        float ascent = font.Ascender / upem * fontSize;
        float descent = Math.Abs((int)font.Descender) / upem * fontSize;
        float lineGap = font.LineGap / upem * fontSize;
        float naturalHeight = MathF.Max(fontSize * 1.15f, ascent + descent + lineGap);
        float naturalBaseline = ascent > 0f ? ascent : fontSize * 0.8f;

        if (_format.LineSpacing > 0f)
        {
            float height = _format.LineSpacingMode == CanvasLineSpacingMode.Proportional
                ? naturalHeight * _format.LineSpacing
                : _format.LineSpacing;
            float baseline = _format.LineSpacingBaseline > 0f
                ? _format.LineSpacingBaseline
                : naturalBaseline * (height / naturalHeight);
            return (height, baseline);
        }

        return (naturalHeight, naturalBaseline);
    }

    private static bool SameRunFormat(CharFormat a, CharFormat b) =>
        b.InlineObject is null &&
        string.Equals(a.FontFamily, b.FontFamily, StringComparison.OrdinalIgnoreCase) &&
        a.FontSize == b.FontSize &&
        a.FontWeight == b.FontWeight &&
        a.FontStyle == b.FontStyle &&
        a.FontStretch == b.FontStretch &&
        a.Underline == b.Underline &&
        a.Strikethrough == b.Strikethrough &&
        Equals(a.Brush, b.Brush) &&
        string.Equals(a.LocaleName, b.LocaleName, StringComparison.OrdinalIgnoreCase);

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasTextLayout));
        }
    }
}

/// <summary>
/// Cross-platform Win2D text analyzer providing script, bidi, line-break, and glyph shaping analysis.
/// </summary>
public sealed class CanvasTextAnalyzer : IDisposable
{
    private readonly string _text;
    private readonly CanvasTextDirection _direction;
    private bool _isDisposed;

    public CanvasTextAnalyzer(
        string text,
        CanvasTextDirection textDirection)
    {
        _text = text ?? throw new ArgumentNullException(nameof(text));
        if (!Enum.IsDefined(textDirection))
        {
            throw new ArgumentOutOfRangeException(nameof(textDirection));
        }
        _direction = textDirection;
    }

    public CanvasTextAnalyzer(
        string text,
        CanvasTextDirection textDirection,
        CanvasNumberSubstitution? numberSubstitution,
        CanvasVerticalGlyphOrientation verticalGlyphOrientation,
        uint bidiLevel)
        : this(text, textDirection)
    {
        _ = numberSubstitution;
        _ = verticalGlyphOrientation;
        _ = bidiLevel;
    }

    public IReadOnlyList<KeyValuePair<CanvasCharacterRange, CanvasAnalyzedScript>> GetScript()
    {
        ThrowIfDisposed();
        if (_text.Length == 0)
        {
            return [];
        }
        return
        [
            new KeyValuePair<CanvasCharacterRange, CanvasAnalyzedScript>(
                new CanvasCharacterRange { CharacterIndex = 0, CharacterCount = _text.Length },
                new CanvasAnalyzedScript { ScriptIdentifier = 1, Shape = CanvasScriptShape.Default })
        ];
    }

    public IReadOnlyList<KeyValuePair<CanvasCharacterRange, CanvasAnalyzedBidi>> GetBidi()
    {
        ThrowIfDisposed();
        if (_text.Length == 0)
        {
            return [];
        }
        uint level = _direction is
            CanvasTextDirection.RightToLeftThenTopToBottom or
            CanvasTextDirection.RightToLeftThenBottomToTop ? 1U : 0U;
        return
        [
            new KeyValuePair<CanvasCharacterRange, CanvasAnalyzedBidi>(
                new CanvasCharacterRange { CharacterIndex = 0, CharacterCount = _text.Length },
                new CanvasAnalyzedBidi { ExplicitLevel = level, ResolvedLevel = level })
        ];
    }

    public CanvasAnalyzedBreakpoint[] GetBreakpoints()
    {
        ThrowIfDisposed();
        var result = new CanvasAnalyzedBreakpoint[_text.Length];
        for (int i = 0; i < _text.Length; i++)
        {
            char ch = _text[i];
            bool isWs = char.IsWhiteSpace(ch);
            bool isNewline = ch is '\r' or '\n';
            result[i] = new CanvasAnalyzedBreakpoint
            {
                BreakBefore = CanvasLineBreakCondition.Neutral,
                BreakAfter = isNewline
                    ? CanvasLineBreakCondition.MustBreak
                    : isWs || ch == '-'
                        ? CanvasLineBreakCondition.CanBreak
                        : CanvasLineBreakCondition.Neutral,
                IsWhitespace = isWs,
                IsSoftHyphen = ch == '\u00AD'
            };
        }
        return result;
    }

    public CanvasGlyph[] GetGlyphs(
        CanvasCharacterRange characterRange,
        CanvasFontFace fontFace,
        float fontSize,
        bool isSideways,
        bool isRightToLeft,
        CanvasAnalyzedScript script) =>
        GetGlyphs(
            characterRange,
            fontFace,
            fontSize,
            isSideways,
            isRightToLeft,
            script,
            string.Empty,
            null,
            null,
            out _,
            out _,
            out _);

    public CanvasGlyph[] GetGlyphs(
        CanvasCharacterRange characterRange,
        CanvasFontFace fontFace,
        float fontSize,
        bool isSideways,
        bool isRightToLeft,
        CanvasAnalyzedScript script,
        string localeName,
        CanvasNumberSubstitution? numberSubstitution,
        IReadOnlyList<KeyValuePair<CanvasCharacterRange, CanvasTypography>>? typographyRanges,
        out int[] clusterMapIndices,
        out bool[] isShapedAloneGlyphs,
        out CanvasGlyphShaping[] glyphShapingResults)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(fontFace);
        if (!float.IsFinite(fontSize) || fontSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        }
        if (characterRange.CharacterIndex < 0 ||
            characterRange.CharacterCount < 0 ||
            characterRange.CharacterIndex + characterRange.CharacterCount > _text.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(characterRange));
        }

        _ = isSideways;
        _ = isRightToLeft;
        _ = script;
        _ = localeName;
        _ = numberSubstitution;
        _ = typographyRanges;

        int count = characterRange.CharacterCount;
        var glyphs = new CanvasGlyph[count];
        clusterMapIndices = new int[count];
        isShapedAloneGlyphs = new bool[count];
        glyphShapingResults = new CanvasGlyphShaping[count];

        TtfFont font = fontFace.Font;
        for (int i = 0; i < count; i++)
        {
            char ch = _text[characterRange.CharacterIndex + i];
            ushort gi = font.GetGlyphIndex((uint)ch);
            float adv = font.GetAdvanceWidth(gi, fontSize);
            glyphs[i] = new CanvasGlyph
            {
                Index = gi,
                Advance = adv,
                AdvanceOffset = 0f,
                AscenderOffset = 0f
            };
            clusterMapIndices[i] = i;
            isShapedAloneGlyphs[i] = true;
            glyphShapingResults[i] = new CanvasGlyphShaping
            {
                Justification = char.IsWhiteSpace(ch)
                    ? CanvasGlyphJustification.Blank
                    : CanvasGlyphJustification.Character,
                IsClusterStart = true,
                IsDiacritic = false,
                IsZeroWidthSpace = ch == '\u200B'
            };
        }

        return glyphs;
    }

    public void Dispose()
    {
        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasTextAnalyzer));
        }
    }
}

public enum CanvasVerticalGlyphOrientation
{
    Default = 0,
    Stacked = 1
}

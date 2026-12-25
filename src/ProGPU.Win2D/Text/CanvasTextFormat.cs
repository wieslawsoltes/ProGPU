using Windows.Foundation;
using Windows.UI.Text;

namespace Microsoft.Graphics.Canvas.Text;

public interface ICanvasTextInlineObject
{
    Size Size { get; }

    float Baseline { get; }

    bool SupportsSideways { get; }

    Rect DrawBounds { get; }

    CanvasLineBreakCondition BreakBefore { get; }

    CanvasLineBreakCondition BreakAfter { get; }

    void Draw(
        ICanvasTextRenderer textRenderer,
        System.Numerics.Vector2 point,
        bool isSideways,
        bool isRightToLeft,
        object? brush);
}

/// <summary>
/// Cross-platform Win2D text format describing font, alignment, wrapping, spacing, and trimming.
/// </summary>
public sealed class CanvasTextFormat : IDisposable
{
    private string _fontFamily = "Segoe UI";
    private float _fontSize = 20f;
    private FontWeight _fontWeight = new() { Weight = 400 };
    private FontStyle _fontStyle = FontStyle.Normal;
    private FontStretch _fontStretch = FontStretch.Normal;
    private CanvasHorizontalAlignment _horizontalAlignment = CanvasHorizontalAlignment.Left;
    private CanvasVerticalAlignment _verticalAlignment = CanvasVerticalAlignment.Top;
    private CanvasWordWrapping _wordWrapping = CanvasWordWrapping.Wrap;
    private CanvasTextDirection _direction = CanvasTextDirection.LeftToRightThenTopToBottom;
    private CanvasDrawTextOptions _options = CanvasDrawTextOptions.Default;
    private float _lineSpacing = -1f;
    private float _lineSpacingBaseline;
    private CanvasLineSpacingMode _lineSpacingMode = CanvasLineSpacingMode.Default;
    private CanvasOpticalAlignment _opticalAlignment = CanvasOpticalAlignment.Default;
    private float _incrementalTabStop = -1f;
    private string _localeName = string.Empty;
    private CanvasTextTrimmingGranularity _trimmingGranularity = CanvasTextTrimmingGranularity.None;
    private string _trimmingDelimiter = string.Empty;
    private int _trimmingDelimiterCount;
    private CanvasTextTrimmingSign _trimmingSign = CanvasTextTrimmingSign.None;
    private ICanvasTextInlineObject? _customTrimmingSign;
    private bool _lastLineWrapping = true;
    private bool _isDisposed;

    public string FontFamily
    {
        get { ThrowIfDisposed(); return _fontFamily; }
        set { ThrowIfDisposed(); _fontFamily = value ?? string.Empty; }
    }

    public float FontSize
    {
        get { ThrowIfDisposed(); return _fontSize; }
        set
        {
            ThrowIfDisposed();
            if (!float.IsFinite(value) || value <= 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _fontSize = value;
        }
    }

    public FontWeight FontWeight
    {
        get { ThrowIfDisposed(); return _fontWeight; }
        set
        {
            ThrowIfDisposed();
            if (value.Weight < 1 || value.Weight > 999)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _fontWeight = value;
        }
    }

    public FontStyle FontStyle
    {
        get { ThrowIfDisposed(); return _fontStyle; }
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _fontStyle = value;
        }
    }

    public FontStretch FontStretch
    {
        get { ThrowIfDisposed(); return _fontStretch; }
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _fontStretch = value;
        }
    }

    public CanvasHorizontalAlignment HorizontalAlignment
    {
        get { ThrowIfDisposed(); return _horizontalAlignment; }
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _horizontalAlignment = value;
        }
    }

    public CanvasVerticalAlignment VerticalAlignment
    {
        get { ThrowIfDisposed(); return _verticalAlignment; }
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _verticalAlignment = value;
        }
    }

    public CanvasWordWrapping WordWrapping
    {
        get { ThrowIfDisposed(); return _wordWrapping; }
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _wordWrapping = value;
        }
    }

    public CanvasTextDirection Direction
    {
        get { ThrowIfDisposed(); return _direction; }
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _direction = value;
        }
    }

    public CanvasDrawTextOptions Options
    {
        get { ThrowIfDisposed(); return _options; }
        set { ThrowIfDisposed(); _options = value; }
    }

    public float LineSpacing
    {
        get { ThrowIfDisposed(); return _lineSpacing; }
        set
        {
            ThrowIfDisposed();
            if (!float.IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _lineSpacing = value;
        }
    }

    public float LineSpacingBaseline
    {
        get { ThrowIfDisposed(); return _lineSpacingBaseline; }
        set
        {
            ThrowIfDisposed();
            if (!float.IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _lineSpacingBaseline = value;
        }
    }

    public CanvasLineSpacingMode LineSpacingMode
    {
        get { ThrowIfDisposed(); return _lineSpacingMode; }
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _lineSpacingMode = value;
        }
    }

    public CanvasOpticalAlignment OpticalAlignment
    {
        get { ThrowIfDisposed(); return _opticalAlignment; }
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _opticalAlignment = value;
        }
    }

    public float IncrementalTabStop
    {
        get { ThrowIfDisposed(); return _incrementalTabStop; }
        set
        {
            ThrowIfDisposed();
            if (!float.IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _incrementalTabStop = value;
        }
    }

    public string LocaleName
    {
        get { ThrowIfDisposed(); return _localeName; }
        set { ThrowIfDisposed(); _localeName = value ?? string.Empty; }
    }

    public CanvasTextTrimmingGranularity TrimmingGranularity
    {
        get { ThrowIfDisposed(); return _trimmingGranularity; }
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _trimmingGranularity = value;
        }
    }

    public string TrimmingDelimiter
    {
        get { ThrowIfDisposed(); return _trimmingDelimiter; }
        set { ThrowIfDisposed(); _trimmingDelimiter = value ?? string.Empty; }
    }

    public int TrimmingDelimiterCount
    {
        get { ThrowIfDisposed(); return _trimmingDelimiterCount; }
        set
        {
            ThrowIfDisposed();
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _trimmingDelimiterCount = value;
        }
    }

    public CanvasTextTrimmingSign TrimmingSign
    {
        get { ThrowIfDisposed(); return _trimmingSign; }
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _trimmingSign = value;
        }
    }

    public ICanvasTextInlineObject? CustomTrimmingSign
    {
        get { ThrowIfDisposed(); return _customTrimmingSign; }
        set { ThrowIfDisposed(); _customTrimmingSign = value; }
    }

    public bool LastLineWrapping
    {
        get { ThrowIfDisposed(); return _lastLineWrapping; }
        set { ThrowIfDisposed(); _lastLineWrapping = value; }
    }

    public static string[] GetSystemFontFamilies() =>
        GetSystemFontFamilies(Array.Empty<string>());

    public static string[] GetSystemFontFamilies(IList<string> localeList)
    {
        _ = localeList;
        return ["Inter", "Segoe UI"];
    }

    public void Dispose()
    {
        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    internal CanvasTextFormat Clone()
    {
        ThrowIfDisposed();
        return new CanvasTextFormat
        {
            _fontFamily = _fontFamily,
            _fontSize = _fontSize,
            _fontWeight = _fontWeight,
            _fontStyle = _fontStyle,
            _fontStretch = _fontStretch,
            _horizontalAlignment = _horizontalAlignment,
            _verticalAlignment = _verticalAlignment,
            _wordWrapping = _wordWrapping,
            _direction = _direction,
            _options = _options,
            _lineSpacing = _lineSpacing,
            _lineSpacingBaseline = _lineSpacingBaseline,
            _lineSpacingMode = _lineSpacingMode,
            _opticalAlignment = _opticalAlignment,
            _incrementalTabStop = _incrementalTabStop,
            _localeName = _localeName,
            _trimmingGranularity = _trimmingGranularity,
            _trimmingDelimiter = _trimmingDelimiter,
            _trimmingDelimiterCount = _trimmingDelimiterCount,
            _trimmingSign = _trimmingSign,
            _customTrimmingSign = _customTrimmingSign,
            _lastLineWrapping = _lastLineWrapping
        };
    }

    internal void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasTextFormat));
        }
    }
}

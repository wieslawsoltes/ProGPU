using System.Collections.Generic;
using System.IO;
using System.Numerics;
using ProGPU.Fonts.Inter;
using ProGPU.Text;
using Windows.Foundation;
using Windows.UI.Text;

namespace Microsoft.Graphics.Canvas.Text;

/// <summary>
/// Cross-platform Win2D font face backed by <see cref="TtfFont"/> metrics and glyph outlines.
/// </summary>
public sealed class CanvasFontFace : IDisposable
{
    private readonly TtfFont _font;
    private readonly string _familyName;
    private readonly string _faceName;
    private readonly FontWeight _weight;
    private readonly FontStyle _style;
    private readonly FontStretch _stretch;
    private readonly CanvasFontSimulations _simulations;
    private bool _isDisposed;

    internal CanvasFontFace(
        TtfFont font,
        string familyName,
        string faceName,
        FontWeight weight,
        FontStyle style,
        FontStretch stretch,
        CanvasFontSimulations simulations = CanvasFontSimulations.None)
    {
        _font = font ?? throw new ArgumentNullException(nameof(font));
        _familyName = string.IsNullOrWhiteSpace(familyName) ? "Inter" : familyName;
        _faceName = string.IsNullOrWhiteSpace(faceName) ? "Regular" : faceName;
        _weight = weight.Weight == 0 ? new FontWeight { Weight = 400 } : weight;
        _style = style;
        _stretch = stretch == FontStretch.Undefined ? FontStretch.Normal : stretch;
        _simulations = simulations;
    }

    internal TtfFont Font
    {
        get
        {
            ThrowIfDisposed();
            return _font;
        }
    }

    public float Ascent => ScaleDesignUnit(_font.Ascender);

    public float Descent => ScaleDesignUnit(Math.Abs((int)_font.Descender));

    public float LineGap => ScaleDesignUnit(_font.LineGap);

    public float CapHeight => Ascent * 0.72f;

    public float LowercaseLetterHeight => Ascent * 0.52f;

    public float UnderlinePosition => -Descent * 0.45f;

    public float UnderlineThickness => MathF.Max(0.05f, Ascent * 0.08f);

    public float StrikethroughPosition => LowercaseLetterHeight * 0.55f;

    public float StrikethroughThickness => UnderlineThickness;

    public Vector2 SubscriptPosition => new(0f, -Descent * 0.35f);

    public Size SubscriptSize => new(0.65d, 0.65d);

    public Vector2 SuperscriptPosition => new(0f, Ascent * 0.45f);

    public Size SuperscriptSize => new(0.65d, 0.65d);

    public bool HasVerticalGlyphVariants => false;

    public bool IsColorFont => false;

    public bool IsSymbolFont => false;

    public CanvasFontFileFormatType FileFormatType =>
        _font.HasCffOutlines
            ? CanvasFontFileFormatType.Cff
            : _font.HasTrueTypeOutlines
                ? CanvasFontFileFormatType.TrueType
                : CanvasFontFileFormatType.Unknown;

    public CanvasFontSimulations Simulations => _simulations;

    public FontWeight Weight => _weight;

    public FontStyle Style => _style;

    public FontStretch Stretch => _stretch;

    public uint GlyphCount
    {
        get
        {
            ThrowIfDisposed();
            return 65535U;
        }
    }

    public IReadOnlyDictionary<string, string> FamilyNames
    {
        get
        {
            ThrowIfDisposed();
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["en-US"] = _familyName
            };
        }
    }

    public IReadOnlyDictionary<string, string> FaceNames
    {
        get
        {
            ThrowIfDisposed();
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["en-US"] = _faceName
            };
        }
    }

    public byte[] Panose
    {
        get
        {
            ThrowIfDisposed();
            return new byte[10];
        }
    }

    public CanvasUnicodeRange[] UnicodeRanges
    {
        get
        {
            ThrowIfDisposed();
            return
            [
                new CanvasUnicodeRange { First = 0x0020U, Last = 0x007EU },
                new CanvasUnicodeRange { First = 0x00A0U, Last = 0x024FU }
            ];
        }
    }

    public bool HasCharacter(uint unicodeValue)
    {
        ThrowIfDisposed();
        return _font.GetGlyphIndex(unicodeValue) != 0;
    }

    public int[] GetGlyphIndices(int[] inputElements)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(inputElements);
        var result = new int[inputElements.Length];
        for (int i = 0; i < inputElements.Length; i++)
        {
            int codePoint = inputElements[i];
            result[i] = codePoint >= 0 ? _font.GetGlyphIndex((uint)codePoint) : 0;
        }
        return result;
    }

    public CanvasGlyphMetrics[] GetGlyphMetrics(int[] glyphs, bool isSideways)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(glyphs);
        var metrics = new CanvasGlyphMetrics[glyphs.Length];
        float upem = _font.UnitsPerEm > 0 ? _font.UnitsPerEm : 1000f;
        for (int i = 0; i < glyphs.Length; i++)
        {
            ushort glyphIndex = (ushort)Math.Clamp(glyphs[i], 0, ushort.MaxValue);
            float advanceWidth = _font.GetAdvanceWidth(glyphIndex, 1f);
            float advanceHeight = _font.GetAdvanceHeight(glyphIndex, 1f);
            if (advanceHeight <= 0f)
            {
                advanceHeight = Ascent + Descent;
            }
            Rect drawBounds = new(0d, -Ascent, advanceWidth, Ascent + Descent);
            if (_font.TryGetGlyphBounds(glyphIndex, out short xMin, out short yMin, out short xMax, out short yMax))
            {
                float x = xMin / upem;
                float y = -yMax / upem;
                float w = MathF.Max(0f, (xMax - xMin) / upem);
                float h = MathF.Max(0f, (yMax - yMin) / upem);
                drawBounds = new Rect(x, y, w, h);
            }

            metrics[i] = new CanvasGlyphMetrics
            {
                LeftSideBearing = (float)drawBounds.X,
                AdvanceWidth = advanceWidth,
                RightSideBearing = MathF.Max(0f, advanceWidth - (float)(drawBounds.X + drawBounds.Width)),
                TopSideBearing = isSideways ? 0f : (float)(Ascent + drawBounds.Y),
                AdvanceHeight = advanceHeight,
                BottomSideBearing = isSideways ? 0f : MathF.Max(0f, Descent - (float)(drawBounds.Y + drawBounds.Height)),
                VerticalOriginY = Ascent,
                DrawBounds = drawBounds
            };
        }
        return metrics;
    }

    public CanvasGlyphMetrics[] GetGdiCompatibleGlyphMetrics(
        float fontSize,
        float dpi,
        Matrix3x2 transform,
        bool useGdiNatural,
        int[] glyphs,
        bool isSideways)
    {
        CanvasContract.ValidateDpi(dpi);
        if (!float.IsFinite(fontSize) || fontSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        }
        if (!CanvasContract.IsFinite(transform))
        {
            throw new ArgumentOutOfRangeException(nameof(transform));
        }

        CanvasGlyphMetrics[] raw = GetGlyphMetrics(glyphs, isSideways);
        for (int i = 0; i < raw.Length; i++)
        {
            raw[i].AdvanceWidth = useGdiNatural
                ? raw[i].AdvanceWidth
                : MathF.Round(raw[i].AdvanceWidth * fontSize) / fontSize;
        }
        return raw;
    }

    public CanvasTextRenderingMode GetRecommendedRenderingMode(
        float fontSize,
        float dpi,
        CanvasTextMeasuringMode measuringMode,
        CanvasTextRenderingParameters? renderingParameters)
    {
        ThrowIfDisposed();
        CanvasContract.ValidateDpi(dpi);
        if (!float.IsFinite(fontSize) || fontSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        }
        if (renderingParameters is not null &&
            renderingParameters.RenderingMode != CanvasTextRenderingMode.Default)
        {
            return renderingParameters.RenderingMode;
        }

        return measuringMode switch
        {
            CanvasTextMeasuringMode.GdiClassic => CanvasTextRenderingMode.GdiClassic,
            CanvasTextMeasuringMode.GdiNatural => CanvasTextRenderingMode.GdiNatural,
            _ => fontSize >= 64f ? CanvasTextRenderingMode.Outline : CanvasTextRenderingMode.NaturalSymmetric
        };
    }

    public CanvasTextGridFit GetRecommendedGridFit(
        float fontSize,
        float dpi,
        CanvasTextMeasuringMode measuringMode,
        CanvasTextRenderingParameters? renderingParameters)
    {
        ThrowIfDisposed();
        CanvasContract.ValidateDpi(dpi);
        if (!float.IsFinite(fontSize) || fontSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        }
        if (renderingParameters is not null &&
            renderingParameters.GridFit != CanvasTextGridFit.Default)
        {
            return renderingParameters.GridFit;
        }
        return measuringMode == CanvasTextMeasuringMode.Natural && fontSize >= 24f
            ? CanvasTextGridFit.Disable
            : CanvasTextGridFit.Enable;
    }

    public IReadOnlyDictionary<string, string> GetInformationalStrings(
        CanvasFontInformation fontInformation)
    {
        ThrowIfDisposed();
        return fontInformation switch
        {
            CanvasFontInformation.Win32FamilyNames or
            CanvasFontInformation.PreferredFamilyNames or
            CanvasFontInformation.WwsFamilyName => FamilyNames,
            CanvasFontInformation.Win32SubfamilyNames or
            CanvasFontInformation.PreferredSubfamilyNames => FaceNames,
            CanvasFontInformation.FullName or
            CanvasFontInformation.PostscriptName => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["en-US"] = $"{_familyName} {_faceName}"
            },
            _ => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        };
    }

    public void Dispose()
    {
        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private float ScaleDesignUnit(int value)
    {
        ThrowIfDisposed();
        float upem = _font.UnitsPerEm > 0 ? _font.UnitsPerEm : 1000f;
        return value / upem;
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasFontFace));
        }
    }
}

/// <summary>
/// Cross-platform Win2D font collection combining bundled Inter faces with installed system fonts.
/// </summary>
public sealed class CanvasFontSet : IDisposable
{
    private readonly List<CanvasFontFace> _fonts;
    private bool _isDisposed;

    public CanvasFontSet(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        _fonts = new List<CanvasFontFace>();
        string localPath = uri.IsAbsoluteUri && uri.IsFile ? uri.LocalPath : uri.OriginalString;
        if (File.Exists(localPath))
        {
            var ttf = new TtfFont(localPath);
            string family = Path.GetFileNameWithoutExtension(localPath);
            _fonts.Add(new CanvasFontFace(
                ttf,
                family,
                "Regular",
                new FontWeight { Weight = 400 },
                FontStyle.Normal,
                FontStretch.Normal));
        }
        else
        {
            throw new FileNotFoundException("Font file not found.", localPath);
        }
    }

    private CanvasFontSet(List<CanvasFontFace> fonts)
    {
        _fonts = fonts;
    }

    public IReadOnlyList<CanvasFontFace> Fonts
    {
        get
        {
            ThrowIfDisposed();
            return _fonts;
        }
    }

    public static CanvasFontSet GetSystemFontSet()
    {
        var faces = new List<CanvasFontFace>
        {
            new(InterFontFamily.Regular, "Inter", "Regular", new FontWeight { Weight = 400 }, FontStyle.Normal, FontStretch.Normal),
            new(InterFontFamily.Bold, "Inter", "Bold", new FontWeight { Weight = 700 }, FontStyle.Normal, FontStretch.Normal),
            new(InterFontFamily.Italic, "Inter", "Italic", new FontWeight { Weight = 400 }, FontStyle.Italic, FontStretch.Normal),
            new(InterFontFamily.GetFont(700, FontSlant.Italic), "Inter", "Bold Italic", new FontWeight { Weight = 700 }, FontStyle.Italic, FontStretch.Normal)
        };
        return new CanvasFontSet(faces);
    }

    public bool TryFindFontFace(CanvasFontFace fontFace, out int index)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(fontFace);
        for (int i = 0; i < _fonts.Count; i++)
        {
            if (ReferenceEquals(_fonts[i], fontFace) ||
                ReferenceEquals(_fonts[i].Font, fontFace.Font))
            {
                index = i;
                return true;
            }
        }
        index = -1;
        return false;
    }

    public CanvasFontSet GetMatchingFonts(CanvasFontProperty[] propertyList)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(propertyList);
        var matched = new List<CanvasFontFace>();
        for (int i = 0; i < _fonts.Count; i++)
        {
            CanvasFontFace face = _fonts[i];
            if (MatchesAll(face, propertyList))
            {
                matched.Add(face);
            }
        }
        return new CanvasFontSet(matched);
    }

    public CanvasFontSet GetMatchingFonts(
        string familyName,
        FontWeight weight,
        FontStretch stretch,
        FontStyle style)
    {
        ThrowIfDisposed();
        var matched = new List<CanvasFontFace>();
        for (int i = 0; i < _fonts.Count; i++)
        {
            CanvasFontFace face = _fonts[i];
            bool familyMatch = string.IsNullOrWhiteSpace(familyName) ||
                (face.FamilyNames.TryGetValue("en-US", out string? name) &&
                 string.Equals(name, familyName, StringComparison.OrdinalIgnoreCase));
            bool weightMatch = weight.Weight == 0 || face.Weight.Weight == weight.Weight;
            bool stretchMatch = stretch == FontStretch.Undefined || face.Stretch == stretch;
            bool styleMatch = face.Style == style;
            if (familyMatch && weightMatch && stretchMatch && styleMatch)
            {
                matched.Add(face);
            }
        }
        return new CanvasFontSet(matched);
    }

    public int CountFontsMatchingProperty(CanvasFontProperty property)
    {
        ThrowIfDisposed();
        int count = 0;
        for (int i = 0; i < _fonts.Count; i++)
        {
            if (MatchesProperty(_fonts[i], property))
            {
                count++;
            }
        }
        return count;
    }

    public CanvasFontProperty[] GetPropertyValues(CanvasFontPropertyIdentifier propertyIdentifier)
    {
        ThrowIfDisposed();
        var values = new List<CanvasFontProperty>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _fonts.Count; i++)
        {
            string value = GetPropertyValue(_fonts[i], propertyIdentifier);
            if (!string.IsNullOrEmpty(value) && seen.Add(value))
            {
                values.Add(new CanvasFontProperty
                {
                    Identifier = propertyIdentifier,
                    Value = value,
                    Locale = "en-US"
                });
            }
        }
        return values.ToArray();
    }

    internal static TtfFont ResolveFont(
        string? familyName,
        FontWeight weight,
        FontStyle style)
    {
        int w = weight.Weight == 0 ? 400 : weight.Weight;
        FontSlant slant = style switch
        {
            FontStyle.Italic => FontSlant.Italic,
            FontStyle.Oblique => FontSlant.Oblique,
            _ => FontSlant.Upright
        };

        if (!string.IsNullOrWhiteSpace(familyName) &&
            !string.Equals(familyName, "Inter", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(familyName, "Segoe UI", StringComparison.OrdinalIgnoreCase))
        {
            TtfFont? matched = FontManager.Default.MatchFamily(
                familyName,
                new FontStyleRequest(w, 5, slant));
            if (matched is not null)
            {
                return matched;
            }
        }

        return InterFontFamily.GetFont(w, slant);
    }

    public void Dispose()
    {
        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private static bool MatchesAll(CanvasFontFace face, CanvasFontProperty[] properties)
    {
        for (int i = 0; i < properties.Length; i++)
        {
            if (!MatchesProperty(face, properties[i]))
            {
                return false;
            }
        }
        return true;
    }

    private static bool MatchesProperty(CanvasFontFace face, CanvasFontProperty property)
    {
        string value = GetPropertyValue(face, property.Identifier);
        return string.Equals(value, property.Value, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetPropertyValue(
        CanvasFontFace face,
        CanvasFontPropertyIdentifier id) => id switch
        {
            CanvasFontPropertyIdentifier.FamilyName or
            CanvasFontPropertyIdentifier.PreferredFamilyName or
            CanvasFontPropertyIdentifier.Win32FamilyName =>
                face.FamilyNames.TryGetValue("en-US", out string? fam) ? fam : string.Empty,
            CanvasFontPropertyIdentifier.FaceName or
            CanvasFontPropertyIdentifier.TypographicFaceName =>
                face.FaceNames.TryGetValue("en-US", out string? fn) ? fn : string.Empty,
            CanvasFontPropertyIdentifier.FullName or
            CanvasFontPropertyIdentifier.PostScriptName =>
                $"{(face.FamilyNames.TryGetValue("en-US", out string? f) ? f : string.Empty)} {(face.FaceNames.TryGetValue("en-US", out string? n) ? n : string.Empty)}".Trim(),
            CanvasFontPropertyIdentifier.Weight => face.Weight.Weight.ToString(),
            CanvasFontPropertyIdentifier.Style => face.Style.ToString(),
            CanvasFontPropertyIdentifier.Stretch => face.Stretch.ToString(),
            _ => string.Empty
        };

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasFontSet));
        }
    }
}

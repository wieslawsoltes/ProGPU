using System.Numerics;
using Windows.Foundation;

namespace Microsoft.Graphics.Canvas.Text;

public enum CanvasWordWrapping
{
    Wrap = 0,
    NoWrap = 1,
    EmergencyBreak = 2,
    WholeWord = 3,
    Character = 4
}

public enum CanvasHorizontalAlignment
{
    Left = 0,
    Right = 1,
    Center = 2,
    Justified = 3
}

public enum CanvasVerticalAlignment
{
    Top = 0,
    Bottom = 1,
    Center = 2
}

public enum CanvasTextDirection
{
    LeftToRightThenTopToBottom = 0,
    RightToLeftThenTopToBottom = 1,
    LeftToRightThenBottomToTop = 2,
    RightToLeftThenBottomToTop = 3,
    TopToBottomThenLeftToRight = 4,
    BottomToTopThenLeftToRight = 5,
    TopToBottomThenRightToLeft = 6,
    BottomToTopThenRightToLeft = 7
}

public enum CanvasOpticalAlignment
{
    Default = 0,
    NoSideBearings = 1
}

public enum CanvasTextTrimmingGranularity
{
    None = 0,
    Character = 1,
    Word = 2
}

public enum CanvasTextTrimmingSign
{
    None = 0,
    Ellipsis = 1
}

public enum CanvasLineSpacingMode
{
    Default = 0,
    Uniform = 1,
    Proportional = 2
}

public enum CanvasTextMeasuringMode
{
    Natural = 0,
    GdiClassic = 1,
    GdiNatural = 2
}

public enum CanvasTextRenderingMode
{
    Default = 0,
    Aliased = 1,
    GdiClassic = 2,
    GdiNatural = 3,
    Natural = 4,
    NaturalSymmetric = 5,
    Outline = 6,
    NaturalSymmetricDownsampled = 7
}

public enum CanvasTextGridFit
{
    Default = 0,
    Disable = 1,
    Enable = 2
}

[Flags]
public enum CanvasDrawTextOptions
{
    Default = 0,
    NoPixelSnap = 1,
    Clip = 2,
    EnableColorFont = 4
}

public enum CanvasGlyphOrientation
{
    Upright = 0,
    Clockwise90Degrees = 1,
    Clockwise180Degrees = 2,
    Clockwise270Degrees = 3
}

public enum CanvasFontFileFormatType
{
    Cff = 0,
    TrueType = 1,
    TrueTypeCollection = 2,
    Type1 = 3,
    Vector = 4,
    Bitmap = 5,
    Unknown = 6,
    RawCff = 7
}

[Flags]
public enum CanvasFontSimulations
{
    None = 0,
    Bold = 1,
    Oblique = 2
}

public enum CanvasFontPropertyIdentifier
{
    None = 0,
    FamilyName = 1,
    PreferredFamilyName = 2,
    FaceName = 3,
    FullName = 4,
    Win32FamilyName = 5,
    PostScriptName = 6,
    DesignScriptLanguageTag = 7,
    SupportedScriptLanguageTag = 8,
    SemanticTag = 9,
    Weight = 10,
    Stretch = 11,
    Style = 12,
    TypographicFaceName = 13,
    Total = 14
}

public enum CanvasFontInformation
{
    None = 0,
    CopyrightNotice = 1,
    VersionStrings = 2,
    Trademark = 3,
    Manufacturer = 4,
    Designer = 5,
    DesignerUrl = 6,
    Description = 7,
    FontVendorUrl = 8,
    LicenseDescription = 9,
    LicenseInfoUrl = 10,
    Win32FamilyNames = 11,
    Win32SubfamilyNames = 12,
    PreferredFamilyNames = 13,
    PreferredSubfamilyNames = 14,
    SampleText = 15,
    FullName = 16,
    PostscriptName = 17,
    PostscriptCidName = 18,
    WwsFamilyName = 19,
    DesignScriptLanguageTag = 20,
    SupportedScriptLanguageTag = 21
}

public enum CanvasScriptShape
{
    Default = 0,
    NoVisual = 1
}

public enum CanvasLineBreakCondition
{
    Neutral = 0,
    CanBreak = 1,
    MayNotBreak = 2,
    MustBreak = 3
}

public enum CanvasNumberSubstitutionMethod
{
    FromCulture = 0,
    Contextual = 1,
    Disabled = 2,
    National = 3,
    Traditional = 4
}

public enum CanvasGlyphJustification
{
    None = 0,
    ArabicBlank = 1,
    Character = 2,
    Blank = 4,
    ArabicNormal = 7,
    ArabicKashida = 8,
    ArabicAlef = 9,
    ArabicHa = 10,
    ArabicRa = 11,
    ArabicBa = 12,
    ArabicBara = 13,
    ArabicSeen = 14,
    ArabicSeenM = 15
}

public enum CanvasTypographyFeatureName
{
    None = 0,
    Default = 1953261156,
    VerticalWriting = 1953654134,
    VerticalAlternatesAndRotation = 846492278,
    AlternativeFractions = 1668441697,
    PetiteCapitalsFromCapitals = 1668297315,
    SmallCapitalsFromCapitals = 1668493923,
    ContextualAlternates = 1953259875,
    CaseSensitiveForms = 1702060387,
    GlyphCompositionDecomposition = 1886217059,
    ContextualLigatures = 1734962275,
    CapitalSpacing = 1886613603,
    ContextualSwash = 1752658787,
    CursivePositioning = 1936880995,
    DiscretionaryLigatures = 1734962276,
    ExpertForms = 1953526629,
    Fractions = 1667330662,
    FullWidth = 1684633446,
    HalfForms = 1718378856,
    HalantForms = 1852596584,
    AlternateHalfWidth = 1953259880,
    HistoricalForms = 1953720680,
    HorizontalKanaAlternates = 1634626408,
    HistoricalLigatures = 1734962280,
    HalfWidth = 1684633448,
    HojoKanjiForms = 1869246312,
    Jis04Forms = 875589738,
    Jis78Forms = 943157354,
    Jis83Forms = 859336810,
    Jis90Forms = 809070698,
    Kerning = 1852990827,
    StandardLigatures = 1634167148,
    LiningFigures = 1836412524,
    LocalizedForms = 1818455916,
    MarkPositioning = 1802658157,
    MathematicalGreek = 1802659693,
    MarkToMarkPositioning = 1802333037,
    AlternateAnnotationForms = 1953259886,
    NlcKanjiForms = 1801677934,
    OldStyleFigures = 1836412527,
    Ordinals = 1852076655,
    ProportionalAlternateWidth = 1953259888,
    PetiteCapitals = 1885430640,
    ProportionalFigures = 1836412528,
    ProportionalWidths = 1684633456,
    QuarterWidths = 1684633457,
    RequiredLigatures = 1734962290,
    RubyNotationForms = 2036495730,
    StylisticAlternates = 1953259891,
    ScientificInferiors = 1718511987,
    SmallCapitals = 1885564275,
    SimplifiedForms = 1819307379,
    StylisticSet1 = 825258867,
    StylisticSet2 = 842036083,
    StylisticSet3 = 858813299,
    StylisticSet4 = 875590515,
    StylisticSet5 = 892367731,
    StylisticSet6 = 909144947,
    StylisticSet7 = 925922163,
    StylisticSet8 = 942699379,
    StylisticSet9 = 959476595,
    StylisticSet10 = 808547187,
    StylisticSet11 = 825324403,
    StylisticSet12 = 842101619,
    StylisticSet13 = 858878835,
    StylisticSet14 = 875656051,
    StylisticSet15 = 892433267,
    StylisticSet16 = 909210483,
    StylisticSet17 = 925987699,
    StylisticSet18 = 942764915,
    StylisticSet19 = 959542131,
    StylisticSet20 = 808612723,
    Subscript = 1935832435,
    Superscript = 1936749939,
    Swash = 1752397683,
    Titling = 1819568500,
    TraditionalNameForms = 1835101812,
    TabularFigures = 1836412532,
    TraditionalForms = 1684107892,
    ThirdWidths = 1684633460,
    Unicase = 1667853941,
    SlashedZero = 1869768058
}

public struct CanvasCharacterRange
{
    public int CharacterIndex;
    public int CharacterCount;
}

public struct CanvasLineMetrics
{
    public int CharacterCount;
    public int TrailingWhitespaceCount;
    public int TerminalNewlineCount;
    public float Height;
    public float Baseline;
    public bool IsTrimmed;
    public float LeadingWhitespaceBefore;
    public float LeadingWhitespaceAfter;
}

public struct CanvasClusterMetrics
{
    public int CharacterCount;
    public float Width;
    public CanvasClusterProperties Properties;
}

[Flags]
public enum CanvasClusterProperties
{
    None = 0,
    CanWrapLineAfter = 1,
    Whitespace = 2,
    Newline = 4,
    SoftHyphen = 8,
    RightToLeft = 16
}

public struct CanvasTextLayoutRegion
{
    public int CharacterIndex;
    public int CharacterCount;
    public Rect LayoutBounds;
}

public struct CanvasGlyph
{
    public int Index;
    public float Advance;
    public float AdvanceOffset;
    public float AscenderOffset;
}

public struct CanvasGlyphMetrics
{
    public float LeftSideBearing;
    public float AdvanceWidth;
    public float RightSideBearing;
    public float TopSideBearing;
    public float AdvanceHeight;
    public float BottomSideBearing;
    public float VerticalOriginY;
    public Rect DrawBounds;
}

public struct CanvasGlyphShaping
{
    public CanvasGlyphJustification Justification;
    public bool IsClusterStart;
    public bool IsDiacritic;
    public bool IsZeroWidthSpace;
}

public struct CanvasUnicodeRange
{
    public uint First;
    public uint Last;
}

public struct CanvasTypographyFeature
{
    public CanvasTypographyFeatureName Name;
    public uint Parameter;

    public CanvasTypographyFeature(CanvasTypographyFeatureName name, uint parameter)
    {
        Name = name;
        Parameter = parameter;
    }
}

public struct CanvasFontProperty
{
    public CanvasFontPropertyIdentifier Identifier;
    public string Value;
    public string Locale;
}

public struct CanvasKerningPairAdjustment
{
    public ushort FirstGlyphIndex;
    public ushort SecondGlyphIndex;
    public int Adjustment;
}

public struct CanvasScaledFont
{
    public CanvasFontFace FontFace;
    public float ScaleFactor;
}

public struct CanvasAnalyzedScript
{
    public int ScriptIdentifier;
    public CanvasScriptShape Shape;
}

public struct CanvasAnalyzedBidi
{
    public uint ExplicitLevel;
    public uint ResolvedLevel;
}

public struct CanvasAnalyzedBreakpoint
{
    public CanvasLineBreakCondition BreakBefore;
    public CanvasLineBreakCondition BreakAfter;
    public bool IsWhitespace;
    public bool IsSoftHyphen;
}

public struct CanvasAnalyzedGlyphOrientation
{
    public CanvasGlyphOrientation GlyphOrientation;
    public uint AdjustedBidiLevel;
    public bool IsSideways;
    public bool IsRightToLeft;
}

public struct CanvasTextTrimmingOptions
{
    public CanvasTextTrimmingGranularity Granularity;
    public string Delimiter;
    public int DelimiterCount;
}

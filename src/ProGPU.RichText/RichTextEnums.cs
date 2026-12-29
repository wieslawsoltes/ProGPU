namespace ProGPU.RichText;

public enum RichTextFlowDirection
{
    LeftToRight = 0,
    RightToLeft = 1
}

public enum RichTextFormatEffect
{
    Off = 0,
    On = 1,
    Toggle = 2,
    Undefined = 3
}

public enum RichTextParagraphAlignment
{
    Undefined = 0,
    Left = 1,
    Center = 2,
    Right = 3,
    Justify = 4
}

public enum RichTextLineSpacingRule
{
    Undefined = 0,
    Single = 1,
    OneAndHalf = 2,
    Double = 3,
    AtLeast = 4,
    Exactly = 5,
    Multiple = 6,
    Percent = 7
}

public enum RichTextMarkerAlignment
{
    Undefined = 0,
    Left = 1,
    Center = 2,
    Right = 3
}

public enum RichTextMarkerStyle
{
    Undefined = 0,
    Parenthesis = 1,
    Parentheses = 2,
    Period = 3,
    Plain = 4,
    Minus = 5,
    NoNumber = 6
}

public enum RichTextMarkerType
{
    Undefined = 0,
    None,
    Bullet,
    Arabic,
    LowercaseEnglishLetter,
    UppercaseEnglishLetter,
    LowercaseRoman,
    UppercaseRoman,
    UnicodeSequence,
    CircledNumber,
    BlackCircleWingding,
    WhiteCircleWingding,
    ArabicWide,
    SimplifiedChinese,
    TraditionalChinese,
    JapanSimplifiedChinese,
    JapanKorea,
    ArabicDictionary,
    ArabicAbjad,
    Hebrew,
    ThaiAlphabetic,
    ThaiNumeric,
    DevanagariVowel,
    DevanagariConsonant,
    DevanagariNumeric
}

public enum RichTextParagraphStyle
{
    Undefined = 0,
    None,
    Normal,
    Heading1,
    Heading2,
    Heading3,
    Heading4,
    Heading5,
    Heading6,
    Heading7,
    Heading8,
    Heading9
}

public enum RichTextTabAlignment
{
    Left = 0,
    Center = 1,
    Right = 2,
    Decimal = 3,
    Bar = 4
}

public enum RichTextTabLeader
{
    Spaces = 0,
    Dots = 1,
    Dashes = 2,
    Lines = 3,
    ThickLines = 4,
    Equals = 5
}

public enum RichTextUnderlineType
{
    Undefined = 0,
    None = 1,
    Single = 2,
    Words = 3,
    Double = 4,
    Dotted = 5,
    Dash = 6,
    DashDot = 7,
    DashDotDot = 8,
    Wave = 9,
    Thick = 10,
    Thin = 11,
    DoubleWave = 12,
    HeavyWave = 13,
    LongDash = 14,
    ThickDash = 15,
    ThickDashDot = 16,
    ThickDashDotDot = 17,
    ThickDotted = 18,
    ThickLongDash = 19
}

public enum RichTextVerticalAlignment
{
    Top = 0,
    Baseline = 1,
    Bottom = 2
}

public enum RichTextScript
{
    Undefined = 0,
    Ansi,
    EastEurope,
    Cyrillic,
    Greek,
    Turkish,
    Hebrew,
    Arabic,
    Baltic,
    Vietnamese,
    Default,
    Symbol,
    Thai,
    ShiftJis,
    GB2312,
    Hangul,
    Big5,
    PC437,
    Oem,
    Mac,
    Armenian,
    Syriac,
    Thaana,
    Devanagari,
    Bengali,
    Gurmukhi,
    Gujarati,
    Oriya,
    Tamil,
    Telugu,
    Kannada,
    Malayalam,
    Sinhala,
    Lao,
    Tibetan,
    Myanmar,
    Georgian,
    Jamo,
    Ethiopic,
    Cherokee,
    Aboriginal,
    Ogham,
    Runic,
    Khmer,
    Mongolian,
    Braille,
    Yi,
    Limbu,
    TaiLe,
    NewTaiLue,
    SylotiNagri,
    Kharoshthi,
    Kayahli,
    UnicodeSymbol,
    Emoji,
    Glagolitic,
    Lisu,
    Vai,
    NKo,
    Osmanya,
    PhagsPa,
    Gothic,
    Deseret,
    Tifinagh
}

public enum RichTextFontStretch
{
    Undefined = 0,
    UltraCondensed = 1,
    ExtraCondensed = 2,
    Condensed = 3,
    SemiCondensed = 4,
    Normal = 5,
    SemiExpanded = 6,
    Expanded = 7,
    ExtraExpanded = 8,
    UltraExpanded = 9
}

public enum RichTextFontStyle
{
    Normal = 0,
    Oblique = 1,
    Italic = 2
}

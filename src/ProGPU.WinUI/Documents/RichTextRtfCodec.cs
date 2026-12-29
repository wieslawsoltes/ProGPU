using System;
using System.Collections.Generic;
using System.Numerics;
using ProGPU.Text;
using ProGPU.Vector;
using NeutralRichText = ProGPU.RichText;

namespace Microsoft.UI.Xaml.Documents;

/// <summary>
/// WinUI adapter over the dependency-free <see cref="NeutralRichText.RichTextRtfCodec"/>.
/// Preserves the exact WinUI <see cref="RichTextSpan"/>, <see cref="Brush"/>, and <see cref="TtfFont"/>
/// surface while sharing one canonical RTF 1.x encoder and decoder across UI layers.
/// </summary>
public static class RichTextRtfCodec
{
    internal readonly record struct ParagraphSpan(
        int Start,
        int Length,
        Microsoft.UI.Text.RichParagraphFormatState Format)
    {
        public bool IsTableRow { get; init; }
        public float[]? TableCellRightEdges { get; init; }
    }

    internal sealed class DecodedDocument
    {
        public required RichTextSpan[] Spans { get; init; }
        public required ParagraphSpan[] Paragraphs { get; init; }
        public RichTextStyle? DocumentDefaultStyle { get; init; }
        public Microsoft.UI.Text.RichParagraphFormatState? DocumentDefaultParagraphFormat { get; init; }
    }

    public static string Encode(IReadOnlyList<RichTextSpan> spans) => Encode(spans, null);

    internal static string Encode(
        IReadOnlyList<RichTextSpan> spans,
        IReadOnlyList<ParagraphSpan>? paragraphs) => Encode(spans, paragraphs, includeFinalEop: false);

    internal static string Encode(
        IReadOnlyList<RichTextSpan> spans,
        IReadOnlyList<ParagraphSpan>? paragraphs,
        bool includeFinalEop)
    {
        ArgumentNullException.ThrowIfNull(spans);
        var neutralSpans = new NeutralRichText.RichTextSpan[spans.Count];
        for (int index = 0; index < spans.Count; index++)
        {
            neutralSpans[index] = new NeutralRichText.RichTextSpan(
                spans[index].Text,
                ToNeutralStyle(spans[index].Style));
        }

        NeutralRichText.RichTextParagraphSpan[]? neutralParagraphs = null;
        if (paragraphs is not null)
        {
            neutralParagraphs = new NeutralRichText.RichTextParagraphSpan[paragraphs.Count];
            for (int index = 0; index < paragraphs.Count; index++)
            {
                ParagraphSpan paragraph = paragraphs[index];
                neutralParagraphs[index] = new NeutralRichText.RichTextParagraphSpan(
                    paragraph.Start,
                    paragraph.Length,
                    ToNeutralParagraphFormat(paragraph.Format))
                {
                    IsTableRow = paragraph.IsTableRow,
                    TableCellRightEdges = paragraph.TableCellRightEdges
                };
            }
        }

        return NeutralRichText.RichTextRtfCodec.Encode(neutralSpans, neutralParagraphs, includeFinalEop);
    }

    public static RichTextSpan[] Decode(string? rtf, RichTextStyle defaultStyle) =>
        DecodeDocument(rtf, defaultStyle).Spans;

    internal static DecodedDocument DecodeDocument(string? rtf, RichTextStyle defaultStyle)
    {
        // Pass null Foreground/Background into the neutral decoder so spans without explicit
        // \cf or \highlight retain defaultStyle's exact Brush instances (including non-solid brushes).
        NeutralRichText.RichTextStyle neutralDefault = ToNeutralStyle(defaultStyle, includeBrushes: false);
        NeutralRichText.RichTextDecodedDocument decoded =
            NeutralRichText.RichTextRtfCodec.DecodeDocument(rtf, neutralDefault);

        RichTextStyle? documentDefaultStyle = decoded.DocumentDefaultStyle is { } neutralDocDefault
            ? FromNeutralStyle(neutralDocDefault, defaultStyle)
            : null;
        RichTextStyle spanFallback = documentDefaultStyle ?? defaultStyle;

        var spans = new RichTextSpan[decoded.Spans.Length];
        for (int index = 0; index < decoded.Spans.Length; index++)
        {
            NeutralRichText.RichTextSpan neutralSpan = decoded.Spans[index];
            spans[index] = new RichTextSpan(
                neutralSpan.Text,
                FromNeutralStyle(neutralSpan.Style, spanFallback));
        }

        var paragraphs = new ParagraphSpan[decoded.Paragraphs.Length];
        for (int index = 0; index < decoded.Paragraphs.Length; index++)
        {
            NeutralRichText.RichTextParagraphSpan paragraph = decoded.Paragraphs[index];
            paragraphs[index] = new ParagraphSpan(
                paragraph.Start,
                paragraph.Length,
                FromNeutralParagraphFormat(paragraph.Format))
            {
                IsTableRow = paragraph.IsTableRow,
                TableCellRightEdges = paragraph.TableCellRightEdges
            };
        }

        return new DecodedDocument
        {
            Spans = spans,
            Paragraphs = paragraphs,
            DocumentDefaultStyle = documentDefaultStyle,
            DocumentDefaultParagraphFormat = decoded.DocumentDefaultParagraphFormat is { } neutralDefaultPara
                ? FromNeutralParagraphFormat(neutralDefaultPara)
                : null
        };
    }

    private static NeutralRichText.RichTextStyle ToNeutralStyle(RichTextStyle style, bool includeBrushes = true)
    {
        string? family = !string.IsNullOrWhiteSpace(style.FontName)
            ? style.FontName
            : style.Font?.FamilyName;
        return new NeutralRichText.RichTextStyle(
            Foreground: includeBrushes ? ToNeutralColor(style.Foreground) : null,
            FontSize: style.FontSize,
            FontName: family,
            IsBold: style.IsBold,
            IsItalic: style.IsItalic,
            IsUnderline: style.IsUnderline,
            Link: style.Link,
            Background: includeBrushes ? ToNeutralColor(style.Background) : null,
            IsStrikethrough: style.IsStrikethrough,
            CharacterSpacing: style.CharacterSpacing,
            BaselineOffset: style.BaselineOffset,
            IsHidden: style.IsHidden,
            IsProtected: style.IsProtected,
            IsAllCaps: style.IsAllCaps,
            IsSmallCaps: style.IsSmallCaps,
            IsOutline: style.IsOutline,
            LanguageTag: style.LanguageTag,
            TextScript: (NeutralRichText.RichTextScript)style.TextScript,
            UnderlineType: (NeutralRichText.RichTextUnderlineType)style.UnderlineType,
            FontWeight: style.FontWeight,
            FontStretch: (NeutralRichText.RichTextFontStretch)style.FontStretch,
            FontStyle: (NeutralRichText.RichTextFontStyle)style.FontStyle,
            Kerning: style.Kerning,
            IsSubscript: style.IsSubscript,
            IsSuperscript: style.IsSuperscript,
            EmbeddedObject: style.EmbeddedObject is { } embedded
                ? new NeutralRichText.RichTextEmbeddedObject(
                    embedded.Width,
                    embedded.Height,
                    embedded.Ascent,
                    (NeutralRichText.RichTextVerticalAlignment)embedded.VerticalAlignment,
                    embedded.AlternateText,
                    embedded.Data.Span)
                : null,
            FlowDirection: style.FlowDirection is { } direction
                ? (NeutralRichText.RichTextFlowDirection)direction
                : null);
    }

    private static RichTextStyle FromNeutralStyle(
        NeutralRichText.RichTextStyle style,
        RichTextStyle fallback)
    {
        string? family = style.FontName;
        return fallback with
        {
            Foreground = style.Foreground is { } fg ? FromNeutralColor(fg) : fallback.Foreground,
            Background = style.Background is { } bg ? FromNeutralColor(bg) : fallback.Background,
            FontSize = style.FontSize,
            FontName = family,
            Font = string.IsNullOrWhiteSpace(family)
                ? fallback.Font
                : FontApi.Manager.MatchFamily(family) ?? fallback.Font,
            IsBold = style.IsBold,
            IsItalic = style.IsItalic,
            IsUnderline = style.IsUnderline,
            UnderlineType = (Microsoft.UI.Text.UnderlineType)style.UnderlineType,
            Link = style.Link,
            IsStrikethrough = style.IsStrikethrough,
            CharacterSpacing = style.CharacterSpacing,
            BaselineOffset = style.BaselineOffset,
            IsHidden = style.IsHidden,
            IsProtected = style.IsProtected,
            IsAllCaps = style.IsAllCaps,
            IsSmallCaps = style.IsSmallCaps,
            IsOutline = style.IsOutline,
            LanguageTag = style.LanguageTag,
            IsSubscript = style.IsSubscript,
            IsSuperscript = style.IsSuperscript,
            EmbeddedObject = style.EmbeddedObject is { } embedded
                ? new RichTextEmbeddedObject(
                    embedded.Width,
                    embedded.Height,
                    embedded.Ascent,
                    (Microsoft.UI.Text.VerticalCharacterAlignment)embedded.VerticalAlignment,
                    embedded.AlternateText,
                    embedded.Data.Span)
                : fallback.EmbeddedObject,
            FlowDirection = style.FlowDirection is { } direction
                ? (FlowDirection)direction
                : null
        };
    }

    private static NeutralRichText.RichTextParagraphFormat ToNeutralParagraphFormat(
        Microsoft.UI.Text.RichParagraphFormatState format)
    {
        var result = new NeutralRichText.RichTextParagraphFormat
        {
            Alignment = (NeutralRichText.RichTextParagraphAlignment)format.Alignment,
            FirstLineIndent = format.FirstLineIndent,
            KeepTogether = (NeutralRichText.RichTextFormatEffect)format.KeepTogether,
            KeepWithNext = (NeutralRichText.RichTextFormatEffect)format.KeepWithNext,
            LeftIndent = format.LeftIndent,
            LineSpacing = format.LineSpacing,
            LineSpacingRule = (NeutralRichText.RichTextLineSpacingRule)format.LineSpacingRule,
            ListAlignment = (NeutralRichText.RichTextMarkerAlignment)format.ListAlignment,
            ListLevelIndex = format.ListLevelIndex,
            ListStart = format.ListStart,
            ListStyle = (NeutralRichText.RichTextMarkerStyle)format.ListStyle,
            ListTab = format.ListTab,
            ListType = (NeutralRichText.RichTextMarkerType)format.ListType,
            NoLineNumber = (NeutralRichText.RichTextFormatEffect)format.NoLineNumber,
            PageBreakBefore = (NeutralRichText.RichTextFormatEffect)format.PageBreakBefore,
            RightIndent = format.RightIndent,
            RightToLeft = (NeutralRichText.RichTextFormatEffect)format.RightToLeft,
            SpaceAfter = format.SpaceAfter,
            SpaceBefore = format.SpaceBefore,
            Style = (NeutralRichText.RichTextParagraphStyle)format.Style,
            WidowControl = (NeutralRichText.RichTextFormatEffect)format.WidowControl,
            DefaultTabStop = format.DefaultTabStop,
            IsTableRow = format.IsTableRow,
            TableCellRightEdges = format.TableCellRightEdges,
            TableCellPadding = format.TableCellPadding,
            TableBorderThickness = format.TableBorderThickness,
            TableBorderColor = ToNeutralColor(format.TableBorderBrush),
            TableCellColumnSpans = format.TableCellColumnSpans,
            TableCellVerticalMergeFlags = format.TableCellVerticalMergeFlags
        };
        if (format.TableCellBackgrounds is { } backgrounds)
        {
            var converted = new NeutralRichText.RichTextColor?[backgrounds.Length];
            for (int index = 0; index < backgrounds.Length; index++)
                converted[index] = ToNeutralColor(backgrounds[index]);
            result.TableCellBackgrounds = converted;
        }
        foreach (Microsoft.UI.Text.RichTextTab tab in format.Tabs)
        {
            result.Tabs.Add(new NeutralRichText.RichTextTab(
                tab.Position,
                (NeutralRichText.RichTextTabAlignment)tab.Alignment,
                (NeutralRichText.RichTextTabLeader)tab.Leader));
        }
        return result;
    }

    private static Microsoft.UI.Text.RichParagraphFormatState FromNeutralParagraphFormat(
        NeutralRichText.RichTextParagraphFormat format)
    {
        var result = new Microsoft.UI.Text.RichParagraphFormatState
        {
            Alignment = (Microsoft.UI.Text.ParagraphAlignment)format.Alignment,
            FirstLineIndent = format.FirstLineIndent,
            KeepTogether = (Microsoft.UI.Text.FormatEffect)format.KeepTogether,
            KeepWithNext = (Microsoft.UI.Text.FormatEffect)format.KeepWithNext,
            LeftIndent = format.LeftIndent,
            LineSpacing = format.LineSpacing,
            LineSpacingRule = (Microsoft.UI.Text.LineSpacingRule)format.LineSpacingRule,
            ListAlignment = (Microsoft.UI.Text.MarkerAlignment)format.ListAlignment,
            ListLevelIndex = format.ListLevelIndex,
            ListStart = format.ListStart,
            ListStyle = (Microsoft.UI.Text.MarkerStyle)format.ListStyle,
            ListTab = format.ListTab,
            ListType = (Microsoft.UI.Text.MarkerType)format.ListType,
            NoLineNumber = (Microsoft.UI.Text.FormatEffect)format.NoLineNumber,
            PageBreakBefore = (Microsoft.UI.Text.FormatEffect)format.PageBreakBefore,
            RightIndent = format.RightIndent,
            RightToLeft = (Microsoft.UI.Text.FormatEffect)format.RightToLeft,
            SpaceAfter = format.SpaceAfter,
            SpaceBefore = format.SpaceBefore,
            Style = (Microsoft.UI.Text.ParagraphStyle)format.Style,
            WidowControl = (Microsoft.UI.Text.FormatEffect)format.WidowControl,
            DefaultTabStop = format.DefaultTabStop,
            IsTableRow = format.IsTableRow,
            TableCellRightEdges = format.TableCellRightEdges,
            TableCellPadding = format.TableCellPadding,
            TableBorderThickness = format.TableBorderThickness,
            TableBorderBrush = format.TableBorderColor is { } borderColor
                ? FromNeutralColor(borderColor)
                : null,
            TableCellColumnSpans = format.TableCellColumnSpans,
            TableCellVerticalMergeFlags = format.TableCellVerticalMergeFlags
        };
        if (format.TableCellBackgrounds is { } backgrounds)
        {
            var converted = new Brush?[backgrounds.Length];
            for (int index = 0; index < backgrounds.Length; index++)
                converted[index] = backgrounds[index] is { } bg ? FromNeutralColor(bg) : null;
            result.TableCellBackgrounds = converted;
        }
        foreach (NeutralRichText.RichTextTab tab in format.Tabs)
        {
            result.Tabs.Add(new Microsoft.UI.Text.RichTextTab(
                tab.Position,
                (Microsoft.UI.Text.TabAlignment)tab.Alignment,
                (Microsoft.UI.Text.TabLeader)tab.Leader));
        }
        return result;
    }

    private static NeutralRichText.RichTextColor? ToNeutralColor(Brush? brush)
    {
        if (brush is SolidColorBrush solid)
        {
            Vector4 value = Vector4.Clamp(solid.Color, Vector4.Zero, Vector4.One);
            return new NeutralRichText.RichTextColor(
                (byte)MathF.Round(value.X * 255f),
                (byte)MathF.Round(value.Y * 255f),
                (byte)MathF.Round(value.Z * 255f));
        }
        return null;
    }

    private static Brush FromNeutralColor(NeutralRichText.RichTextColor color) =>
        new SolidColorBrush(new Vector4(color.Red / 255f, color.Green / 255f, color.Blue / 255f, 1f));
}

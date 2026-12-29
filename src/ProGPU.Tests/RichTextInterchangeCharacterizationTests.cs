using System.Numerics;
using System.Reflection;
using System.Text;
using ProGPU.Vector;
using Xunit;
using NeutralRichText = ProGPU.RichText;
using WinUiDocuments = Microsoft.UI.Xaml.Documents;
using WinUiText = Microsoft.UI.Text;
using WinUiXaml = Microsoft.UI.Xaml;

namespace ProGPU.Tests;

/// <summary>
/// Characterization and parity tests for the extracted dependency-free <c>ProGPU.RichText</c>
/// package and its <c>ProGPU.WinUI</c> delegation layer (see issue #563).
/// </summary>
public sealed class RichTextInterchangeCharacterizationTests
{
    private static readonly byte[] MinimalPngHeader =
    [
        137, 80, 78, 71, 13, 10, 26, 10,
        0, 0, 0, 13, 73, 72, 68, 82
    ];

    [Fact]
    public void ProGpuRichTextAssemblyHasZeroNonBclDependencies()
    {
        Assembly assembly = typeof(NeutralRichText.RichTextBuffer).Assembly;
        AssemblyName[] references = assembly.GetReferencedAssemblies();

        Assert.NotEmpty(references);
        foreach (AssemblyName reference in references)
        {
            string name = reference.Name ?? string.Empty;
            Assert.True(
                name.Equals("System.Runtime", StringComparison.Ordinal) ||
                name.StartsWith("System.", StringComparison.Ordinal),
                $"ProGPU.RichText must remain dependency-free, but referenced '{name}'.");
        }
    }

    [Fact]
    public void StyledSpansRtfOutputMatchesPinnedCharacterizationAndWinUiDelegation()
    {
        var neutralSpans = new[]
        {
            new NeutralRichText.RichTextSpan(
                "Hello ",
                new NeutralRichText.RichTextStyle(
                    Foreground: new NeutralRichText.RichTextColor(255, 0, 0),
                    FontSize: 12f,
                    FontName: "Consolas",
                    IsBold: true,
                    LanguageTag: "en-US")),
            new NeutralRichText.RichTextSpan(
                "World!\n",
                new NeutralRichText.RichTextStyle(
                    Foreground: new NeutralRichText.RichTextColor(0, 128, 255),
                    Background: new NeutralRichText.RichTextColor(255, 255, 0),
                    FontSize: 14.5f,
                    FontName: "Segoe UI",
                    IsItalic: true,
                    IsUnderline: true,
                    UnderlineType: NeutralRichText.RichTextUnderlineType.Wave,
                    IsStrikethrough: true,
                    IsSuperscript: true,
                    CharacterSpacing: 1.5f,
                    FlowDirection: NeutralRichText.RichTextFlowDirection.LeftToRight)),
            new NeutralRichText.RichTextSpan(
                @"Escaped {braces} \slash" + "\t" + "café 日本語",
                new NeutralRichText.RichTextStyle(
                    FontSize: 11f,
                    Link: "https://example.org/docs",
                    IsSmallCaps: true,
                    IsOutline: true))
        };

        var winUiSpans = new[]
        {
            new WinUiDocuments.RichTextSpan(
                "Hello ",
                new WinUiDocuments.RichTextStyle(
                    Foreground: new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                    FontSize: 12f,
                    FontName: "Consolas",
                    IsBold: true,
                    LanguageTag: "en-US")),
            new WinUiDocuments.RichTextSpan(
                "World!\n",
                new WinUiDocuments.RichTextStyle(
                    Foreground: new SolidColorBrush(new Vector4(0f, 128f / 255f, 1f, 1f)),
                    Background: new SolidColorBrush(new Vector4(1f, 1f, 0f, 1f)),
                    FontSize: 14.5f,
                    FontName: "Segoe UI",
                    IsItalic: true,
                    IsUnderline: true,
                    UnderlineType: WinUiText.UnderlineType.Wave,
                    IsStrikethrough: true,
                    IsSuperscript: true,
                    CharacterSpacing: 1.5f,
                    FlowDirection: WinUiXaml.FlowDirection.LeftToRight)),
            new WinUiDocuments.RichTextSpan(
                @"Escaped {braces} \slash" + "\t" + "café 日本語",
                new WinUiDocuments.RichTextStyle(
                    Foreground: null,
                    FontSize: 11f,
                    Link: "https://example.org/docs",
                    IsSmallCaps: true,
                    IsOutline: true))
        };

        string neutralRtf = NeutralRichText.RichTextRtfCodec.Encode(neutralSpans);
        string winUiRtf = WinUiDocuments.RichTextRtfCodec.Encode(winUiSpans);

        const string expectedRtf =
            @"{\rtf1\ansi\deff0\uc1\deflang1033" +
            @"{\fonttbl{\f0\fnil Segoe UI;}{\f1\fnil Consolas;}}" +
            @"{\colortbl;\red255\green0\blue0;\red0\green128\blue255;\red255\green255\blue0;}" +
            @"\viewkind4 " +
            @"{\f1 \lang1033 \cf1 \b \fs24 Hello }" +
            @"{\f0 \ltrch \cf2 \highlight3 \i \ulwave \strike \super \expndtw30 \fs29 World!\par }" +
            @"{\field{\*\fldinst HYPERLINK ""https://example.org/docs""}{\fldrslt {\scaps \outl \fs22 Escaped \{braces\} \\slash\tab caf\u233? \u26085?\u26412?\u-30050?}}}}";

        Assert.Equal(expectedRtf, neutralRtf);
        Assert.Equal(expectedRtf, winUiRtf);

        NeutralRichText.RichTextSpan[] decodedNeutral = NeutralRichText.RichTextRtfCodec.Decode(
            neutralRtf,
            new NeutralRichText.RichTextStyle(FontSize: 12f));
        WinUiDocuments.RichTextSpan[] decodedWinUi = WinUiDocuments.RichTextRtfCodec.Decode(
            winUiRtf,
            new WinUiDocuments.RichTextStyle(Foreground: null, FontSize: 12f));

        Assert.Equal(decodedNeutral.Length, decodedWinUi.Length);
        Assert.Equal("Hello World!\nEscaped {braces} \\slash\tcafé 日本語", ConcatText(decodedNeutral));
        Assert.Equal("Hello World!\nEscaped {braces} \\slash\tcafé 日本語", ConcatText(decodedWinUi));
        Assert.Equal("Consolas", decodedNeutral[0].Style.FontName);
        Assert.Equal(new NeutralRichText.RichTextColor(255, 0, 0), decodedNeutral[0].Style.Foreground);
        Assert.True(decodedNeutral[0].Style.IsBold);
        Assert.Equal(NeutralRichText.RichTextUnderlineType.Wave, decodedNeutral[1].Style.UnderlineType);
        Assert.True(decodedNeutral[1].Style.IsSuperscript);
        Assert.Equal(new NeutralRichText.RichTextColor(255, 255, 0), decodedNeutral[1].Style.Background);
        Assert.Equal("https://example.org/docs", decodedNeutral[^1].Style.Link);
        Assert.Equal("https://example.org/docs", decodedWinUi[^1].Style.Link);
    }

    [Fact]
    public void ParagraphsTabsListsTablesAndPicturesRoundTripIdentically()
    {
        var listFormat = new NeutralRichText.RichTextParagraphFormat
        {
            Alignment = NeutralRichText.RichTextParagraphAlignment.Center,
            RightToLeft = NeutralRichText.RichTextFormatEffect.On,
            FirstLineIndent = 12f,
            LeftIndent = 24f,
            RightIndent = 6f,
            SpaceBefore = 4f,
            SpaceAfter = 8f,
            KeepTogether = NeutralRichText.RichTextFormatEffect.On,
            KeepWithNext = NeutralRichText.RichTextFormatEffect.On,
            PageBreakBefore = NeutralRichText.RichTextFormatEffect.On,
            WidowControl = NeutralRichText.RichTextFormatEffect.Off,
            LineSpacingRule = NeutralRichText.RichTextLineSpacingRule.Double,
            LineSpacing = 2f,
            ListType = NeutralRichText.RichTextMarkerType.Bullet,
            ListStart = 1,
            ListLevelIndex = 2,
            DefaultTabStop = 40f
        };
        listFormat.Tabs.Add(new NeutralRichText.RichTextTab(
            72f,
            NeutralRichText.RichTextTabAlignment.Right,
            NeutralRichText.RichTextTabLeader.Dots));

        var tableFormat = new NeutralRichText.RichTextParagraphFormat
        {
            IsTableRow = true,
            TableCellPadding = 6f,
            TableBorderThickness = 1.5f,
            TableBorderColor = new NeutralRichText.RichTextColor(64, 64, 64),
            TableCellRightEdges = [100f, 200f, 300f],
            TableCellColumnSpans = [2, 1],
            TableCellBackgrounds =
            [
                new NeutralRichText.RichTextColor(240, 240, 240),
                null
            ],
            TableCellVerticalMergeFlags = [1, 0]
        };

        var picture = new NeutralRichText.RichTextEmbeddedObject(
            width: 32,
            height: 24,
            ascent: 24,
            verticalAlignment: NeutralRichText.RichTextVerticalAlignment.Baseline,
            alternateText: "Logo",
            data: MinimalPngHeader);

        var spans = new[]
        {
            new NeutralRichText.RichTextSpan("Item\n", new NeutralRichText.RichTextStyle(FontSize: 12f)),
            new NeutralRichText.RichTextSpan("Merged\tRight\n", new NeutralRichText.RichTextStyle(FontSize: 12f)),
            new NeutralRichText.RichTextSpan("\uFFFC", new NeutralRichText.RichTextStyle(FontSize: 12f, EmbeddedObject: picture))
        };
        var paragraphs = new[]
        {
            new NeutralRichText.RichTextParagraphSpan(0, 4, listFormat),
            new NeutralRichText.RichTextParagraphSpan(5, 12, tableFormat)
            {
                IsTableRow = true,
                TableCellRightEdges = [100f, 200f, 300f]
            },
            new NeutralRichText.RichTextParagraphSpan(18, 1, new NeutralRichText.RichTextParagraphFormat())
        };

        string rtf = NeutralRichText.RichTextRtfCodec.Encode(spans, paragraphs, includeFinalEop: false);
        Assert.Contains(@"\deftab800", rtf);
        Assert.Contains(@"\qc\rtlpar\fi240\li480\ri120\sb80\sa160\keep\keepn\pagebb\nowidctlpar\sl480\slmult1\tqr\tldot\tx1440{\pn\pnlvlblt\pndec\pnstart1}\ilvl2", rtf);
        Assert.Contains(@"\trowd\intbl\clmgf\clvmgf", rtf);
        Assert.Contains(@"\clmrg", rtf);
        Assert.Contains(@"{\pict\pngblip\picw32\pich24\picwgoal640\pichgoal480{\*\progpualt 4c6f676f}", rtf);

        NeutralRichText.RichTextDecodedDocument decoded = NeutralRichText.RichTextRtfCodec.DecodeDocument(
            rtf,
            new NeutralRichText.RichTextStyle(FontSize: 12f));

        Assert.Equal(3, decoded.Paragraphs.Length);
        NeutralRichText.RichTextParagraphFormat decodedList = decoded.Paragraphs[0].Format;
        Assert.Equal(NeutralRichText.RichTextParagraphAlignment.Center, decodedList.Alignment);
        Assert.Equal(NeutralRichText.RichTextFormatEffect.On, decodedList.RightToLeft);
        Assert.Equal(12f, decodedList.FirstLineIndent);
        Assert.Equal(24f, decodedList.LeftIndent);
        Assert.Equal(NeutralRichText.RichTextLineSpacingRule.Double, decodedList.LineSpacingRule);
        // Pin exact pre-extraction behavior: encoder emits \pnlvlblt\pndec\pnstart1,
        // so \pndec resolves to Arabic on round-trip, while pure \pnlvlblt decodes as Bullet.
        Assert.Equal(NeutralRichText.RichTextMarkerType.Arabic, decodedList.ListType);
        Assert.Equal(2, decodedList.ListLevelIndex);
        NeutralRichText.RichTextDecodedDocument bulletDecoded = NeutralRichText.RichTextRtfCodec.DecodeDocument(
            @"{\rtf1\ansi{\pard{\pn\pnlvlblt\pnstart1}Bullet item\par}}",
            new NeutralRichText.RichTextStyle(FontSize: 12f));
        Assert.Equal(NeutralRichText.RichTextMarkerType.Bullet, bulletDecoded.Paragraphs[0].Format.ListType);
        Assert.Single(decodedList.Tabs);
        Assert.Equal(72f, decodedList.Tabs[0].Position);
        Assert.Equal(NeutralRichText.RichTextTabAlignment.Right, decodedList.Tabs[0].Alignment);
        Assert.Equal(NeutralRichText.RichTextTabLeader.Dots, decodedList.Tabs[0].Leader);

        Assert.True(decoded.Paragraphs[1].IsTableRow);
        Assert.Equal([2, 1], decoded.Paragraphs[1].Format.TableCellColumnSpans!);
        Assert.Equal([1, 0], decoded.Paragraphs[1].Format.TableCellVerticalMergeFlags!);
        Assert.Equal(new NeutralRichText.RichTextColor(64, 64, 64), decoded.Paragraphs[1].Format.TableBorderColor);

        NeutralRichText.RichTextSpan pictureSpan = Assert.Single(decoded.Spans, s => s.Text == "\uFFFC");
        Assert.NotNull(pictureSpan.Style.EmbeddedObject);
        Assert.Equal(32, pictureSpan.Style.EmbeddedObject!.Width);
        Assert.Equal(24, pictureSpan.Style.EmbeddedObject.Height);
        Assert.Equal("Logo", pictureSpan.Style.EmbeddedObject.AlternateText);
        Assert.True(pictureSpan.Style.EmbeddedObject.HasSupportedImageHeader);
        Assert.Equal(MinimalPngHeader, pictureSpan.Style.EmbeddedObject.Data.ToArray());
    }

    [Fact]
    public void Windows1252EscapesUnknownDestinationsAndPlainFallbackDecodeCorrectly()
    {
        const string rtf = @"{\rtf1\ansi{\info{\title Ignored}}{\*\generator Test}\'80 \'93Hi\'94\'97ok\~x\_y}";
        NeutralRichText.RichTextSpan[] spans = NeutralRichText.RichTextRtfCodec.Decode(
            rtf,
            new NeutralRichText.RichTextStyle(FontSize: 12f));

        Assert.Equal("\u20AC \u201CHi\u201D\u2014ok\u00A0x\u2011y", ConcatText(spans));

        NeutralRichText.RichTextSpan[] plain = NeutralRichText.RichTextRtfCodec.Decode(
            "Plain text",
            new NeutralRichText.RichTextStyle(FontSize: 10f));
        Assert.Single(plain);
        Assert.Equal("Plain text", plain[0].Text);
        Assert.Equal(10f, plain[0].Style.FontSize);
    }

    [Fact]
    public void WinUiDecoderPreservesNonSolidFallbackBrushWhenColorNotSpecifiedInRtf()
    {
        var gradient = new LinearGradientBrush(
            new Vector2(0f, 0f),
            new Vector2(1f, 0f),
            [new GradientStop(new Vector4(1f, 0f, 0f, 1f), 0f), new GradientStop(new Vector4(0f, 0f, 1f, 1f), 1f)]);
        var fallback = new WinUiDocuments.RichTextStyle(Foreground: gradient, FontSize: 12f);

        WinUiDocuments.RichTextSpan[] spans = WinUiDocuments.RichTextRtfCodec.Decode(
            @"{\rtf1\ansi{\colortbl;\red0\green255\blue0;}Default {\cf1 Green} \plain Back}",
            fallback);

        Assert.Equal(3, spans.Length);
        Assert.Same(gradient, spans[0].Style.Foreground);
        SolidColorBrush green = Assert.IsType<SolidColorBrush>(spans[1].Style.Foreground);
        Assert.Equal(1f, green.Color.Y);
        Assert.Same(gradient, spans[2].Style.Foreground);
    }

    [Fact]
    public void RichTextBufferOperationsAndWinUiBufferStayInLockstep()
    {
        var neutral = new NeutralRichText.RichTextBuffer();
        var winUi = new WinUiDocuments.RichTextBuffer();

        var nBase = new NeutralRichText.RichTextStyle(FontSize: 12f);
        var wBase = new WinUiDocuments.RichTextStyle(Foreground: null, FontSize: 12f);

        neutral.SetText("Alpha\nBeta\r\nGamma", nBase);
        winUi.SetText("Alpha\nBeta\r\nGamma", wBase);

        neutral.SetStyle(6, 4, s => s with { IsBold = true });
        winUi.SetStyle(6, 4, s => s with { IsBold = true });

        Assert.True(neutral.AllStyles(6, 4, s => s.IsBold));
        Assert.True(winUi.AllStyles(6, 4, s => s.IsBold));
        Assert.True(neutral.AnyStyle(0, neutral.Length, s => s.IsBold));
        Assert.True(winUi.AnyStyle(0, winUi.Length, s => s.IsBold));

        NeutralRichText.RichTextBufferSnapshot nSnap = neutral.CreateSnapshot();
        WinUiDocuments.RichTextBufferSnapshot wSnap = winUi.CreateSnapshot();

        neutral.Insert(5, "!", nBase with { IsItalic = true });
        winUi.Insert(5, "!", wBase with { IsItalic = true });
        neutral.Delete(0, 2);
        winUi.Delete(0, 2);
        neutral.Replace(1, 3, [new NeutralRichText.RichTextSpan("XYZ", nBase)]);
        winUi.Replace(1, 3, [new WinUiDocuments.RichTextSpan("XYZ", wBase)]);

        Assert.Equal(winUi.GetText(), neutral.GetText());
        Assert.Equal(winUi.Length, neutral.Length);
        Assert.Equal(winUi.Spans.Count, neutral.Spans.Count);
        Assert.Equal(winUi.GetSpans(1, 6).Length, neutral.GetSpans(1, 6).Length);

        // Paragraph boundaries match identically across LF and CRLF
        Assert.Equal(0, neutral.FindParagraphStart(3));
        Assert.Equal(neutral.FindParagraphEndIncludingSeparator(0), winUi.FindParagraphEndIncludingSeparator(0));
        int secondParaStart = neutral.FindParagraphEndIncludingSeparator(0);
        Assert.Equal(secondParaStart, neutral.FindParagraphStart(secondParaStart + 2));
        Assert.Equal(
            neutral.FindParagraphEndIncludingSeparator(secondParaStart),
            winUi.FindParagraphEndIncludingSeparator(secondParaStart));

        // Undo snapshot restoration
        neutral.Restore(nSnap);
        winUi.Restore(wSnap);
        Assert.Equal("Alpha\nBeta\r\nGamma", neutral.GetText());
        Assert.Equal(winUi.GetText(), neutral.GetText());
        Assert.True(neutral.TryConsumeChange(out NeutralRichText.RichTextBufferChange change));
        Assert.True(change.TextChanged);
        Assert.True(change.RequiresFullProjection);
    }

    private static string ConcatText(IReadOnlyList<NeutralRichText.RichTextSpan> spans)
    {
        var sb = new StringBuilder();
        foreach (NeutralRichText.RichTextSpan span in spans) sb.Append(span.Text);
        return sb.ToString();
    }

    private static string ConcatText(IReadOnlyList<WinUiDocuments.RichTextSpan> spans)
    {
        var sb = new StringBuilder();
        foreach (WinUiDocuments.RichTextSpan span in spans) sb.Append(span.Text);
        return sb.ToString();
    }
}

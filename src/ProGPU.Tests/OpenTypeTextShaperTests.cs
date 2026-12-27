using ProGPU.Fonts.Inter;
using ProGPU.Text.Shaping;
using ProGPU.Text;
using Xunit;

namespace ProGPU.Tests;

public sealed class OpenTypeTextShaperTests
{
    [Fact]
    public void InterExposesDocumentedOpenTypeFeatures()
    {
        IReadOnlyList<string> tags = InterFontFamily.Regular.GetOpenTypeFeatureTags();

        foreach (string tag in new[]
                 {
                     "aalt", "calt", "case", "ccmp", "cpsp", "dlig", "dnom", "frac", "kern", "locl",
                     "mark", "mkmk", "numr", "ordn", "pnum", "salt", "sinf", "subs", "sups", "tnum", "zero",
                     "ss01", "ss02", "ss03", "ss04", "ss05", "ss06", "ss07", "ss08",
                     "cv01", "cv02", "cv03", "cv04", "cv05", "cv06", "cv07", "cv08",
                     "cv09", "cv10", "cv11", "cv12", "cv13", "cv14"
                 })
        {
            Assert.Contains(tag, tags);
        }
    }

    [Theory]
    [InlineData("calt", "-> --> ---> => ==> <->")]
    [InlineData("dlig", "ff ffi fft ft fi tt tf df dt")]
    [InlineData("case", "abc (def) [ghi] {ui}")]
    [InlineData("frac", "1/2 12/25")]
    [InlineData("numr", "0123456789")]
    [InlineData("dnom", "0123456789")]
    [InlineData("sups", "X0123456789")]
    [InlineData("subs", "H0123456789")]
    [InlineData("tnum", "0123456789")]
    [InlineData("zero", "O0")]
    [InlineData("kern", "AVATAR To Wa Yo")]
    [InlineData("cpsp", "INTER")]
    [InlineData("ordn", "1a 2o 3a 4o")]
    [InlineData("salt", "1 3 4 6 9 I l a G t")]
    [InlineData("aalt", "1 3 4 6 9 I l a G t")]
    [InlineData("pnum", "0123456789")]
    [InlineData("sinf", "H2O SF6 H2SO4")]
    [InlineData("ss01", "1234567890")]
    [InlineData("ss02", "WP0ACO9XSI1lO0")]
    [InlineData("ss03", "“Inter,” ‘interface,’")]
    [InlineData("ss04", "I1l O0 S5 G6 B8")]
    [InlineData("ss05", "0123456789 ABCDEFG")]
    [InlineData("ss06", "0123456789 ABCDEFG")]
    [InlineData("ss07", ".,:;!? ¿¡")]
    [InlineData("ss08", "“Inter” ‘UI’")]
    [InlineData("cv01", "1")]
    [InlineData("cv02", "4")]
    [InlineData("cv03", "6")]
    [InlineData("cv04", "9")]
    [InlineData("cv05", "l ł ƚ ɫ")]
    [InlineData("cv06", "u")]
    [InlineData("cv07", "ß")]
    [InlineData("cv08", "I")]
    [InlineData("cv09", "3")]
    [InlineData("cv10", "G")]
    [InlineData("cv11", "a")]
    [InlineData("cv12", "f")]
    [InlineData("cv13", "t")]
    [InlineData("cv14", "ẞ")]
    public void DocumentedInterFeatureChangesRetainedGlyphsOrPositioning(string tag, string sample)
    {
        IReadOnlyList<ShapedGlyph> disabled = OpenTypeTextShaper.Shape(
            sample,
            InterFontFamily.Regular,
            32f,
            FeatureOptions(tag, enabled: false));
        IReadOnlyList<ShapedGlyph> enabled = OpenTypeTextShaper.Shape(
            sample,
            InterFontFamily.Regular,
            32f,
            FeatureOptions(tag, enabled: true));

        Assert.NotEqual(Signature(disabled), Signature(enabled));
    }

    [Fact]
    public void InterCompositionAndMarkAttachmentAreAppliedDuringLayoutShaping()
    {
        AssertFeatureChanges("ccmp", "i\u0307", new OpenTypeFeatureSetting("calt", 0));
        AssertFeatureChanges("mark", "x\u0301", new OpenTypeFeatureSetting("ccmp", 0));
        AssertFeatureChanges("mkmk", "x\u0301\u0308", new OpenTypeFeatureSetting("ccmp", 0));
    }

    [Fact]
    public void InterLocalizedRomanianFormsHonorLanguageSelection()
    {
        const string sample = "ş ţ Ş Ţ";
        IReadOnlyList<ShapedGlyph> disabled = OpenTypeTextShaper.Shape(sample, InterFontFamily.Regular, 32f, new TextShapingOptions
        {
            Script = "latn",
            Language = "ro",
            Features = [new OpenTypeFeatureSetting("locl", 0)]
        });
        IReadOnlyList<ShapedGlyph> enabled = OpenTypeTextShaper.Shape(sample, InterFontFamily.Regular, 32f, new TextShapingOptions
        {
            Script = "latn",
            Language = "ro",
            Features = [new OpenTypeFeatureSetting("locl")]
        });

        Assert.NotEqual(Signature(disabled), Signature(enabled));
    }

    [Fact]
    public void InterOptionalFeaturesProduceRetainedGlyphSubstitutionsAndPositioning()
    {
        TtfFont font = InterFontFamily.Regular;
        IReadOnlyList<ShapedGlyph> normalZero = OpenTypeTextShaper.Shape("0", font, 32f, Features());
        IReadOnlyList<ShapedGlyph> slashedZero = OpenTypeTextShaper.Shape("0", font, 32f, Features("zero"));
        Assert.NotEqual(normalZero[0].GlyphIndex, slashedZero[0].GlyphIndex);

        IReadOnlyList<ShapedGlyph> proportional = OpenTypeTextShaper.Shape("0123456789", font, 32f, Features());
        IReadOnlyList<ShapedGlyph> tabular = OpenTypeTextShaper.Shape("0123456789", font, 32f, Features("tnum"));
        Assert.True(proportional.Select(glyph => glyph.AdvanceX).Distinct().Count() > 1);
        Assert.Single(tabular.Select(glyph => glyph.AdvanceX).Distinct());

        IReadOnlyList<ShapedGlyph> ordinaryFraction = OpenTypeTextShaper.Shape("1/2", font, 32f, Features());
        IReadOnlyList<ShapedGlyph> fraction = OpenTypeTextShaper.Shape("1/2", font, 32f, Features("frac"));
        Assert.NotEqual(
            ordinaryFraction.Select(glyph => glyph.GlyphIndex),
            fraction.Select(glyph => glyph.GlyphIndex));
    }

    [Fact]
    public void AlternateFeatureIntegerSelectsDifferentAlternateGlyphs()
    {
        TtfFont font = InterFontFamily.Regular;
        IReadOnlyList<ShapedGlyph> first = OpenTypeTextShaper.Shape(
            "1",
            font,
            32f,
            TextShapingOptions.WithFeatures(new OpenTypeFeatureSetting("aalt", 1)));
        IReadOnlyList<ShapedGlyph> second = OpenTypeTextShaper.Shape(
            "1",
            font,
            32f,
            TextShapingOptions.WithFeatures(new OpenTypeFeatureSetting("aalt", 2)));

        Assert.NotEqual(first[0].GlyphIndex, second[0].GlyphIndex);
    }

    [Fact]
    public void VariableKerningMatchesHarfBuzzReferenceAtMidAxisInstance()
    {
        TtfFont font = InterFontFamily.GetVariableFont(537, 23);
        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape("AVATAR", font, font.UnitsPerEm);

        Assert.Equal(new ushort[] { 2, 456, 2, 411, 2, 384 }, glyphs.Select(static glyph => glyph.GlyphIndex));
        Assert.Equal(new[] { 1250f, 1246f, 1241f, 1119f, 1430f, 1321f }, glyphs.Select(static glyph => glyph.AdvanceX));
    }

    [Theory]
    [InlineData("A<", 2, 1529, 1430, 1341)]
    [InlineData("DЖ", 84, 1072, 1347, 2014)]
    [InlineData("Ǝ_", 122, 1543, 1234, 951)]
    [InlineData("Fȉ", 137, 706, 1335, 491)]
    [InlineData("H_", 161, 1543, 1501, 951)]
    [InlineData("IƗ", 197, 201, 601, 691)]
    public void VariablePairSetDeviceOffsetsMatchHarfBuzzReference(
        string text,
        ushort firstGlyph,
        ushort secondGlyph,
        int firstAdvance,
        int secondAdvance)
    {
        TtfFont font = InterFontFamily.GetVariableFont(537, 23);
        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape(text, font, font.UnitsPerEm);

        Assert.Equal(new[] { firstGlyph, secondGlyph }, glyphs.Select(static glyph => glyph.GlyphIndex));
        Assert.Equal(new[] { (float)firstAdvance, secondAdvance }, glyphs.Select(static glyph => glyph.AdvanceX));
    }

    [Fact]
    public void PrintableAsciiDataGridLabelMatchesHarfBuzzReference()
    {
        TtfFont font = InterFontFamily.Regular;
        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape(
            "Dispatcher.QueueEvent #428",
            font,
            font.UnitsPerEm);

        Assert.Equal(
            new ushort[]
            {
                84, 689, 871, 843, 507, 889, 586, 670, 614, 852, 1502, 382, 915,
                614, 915, 614, 95, 980, 614, 773, 889, 1777, 1453, 1346, 1343, 1351
            },
            glyphs.Select(static glyph => glyph.GlyphIndex));
        Assert.Equal(
            new float[]
            {
                1478, 496, 1081, 1274, 1150, 650, 1170, 1211, 1194, 643, 500, 1566, 1211,
                1194, 1211, 1194, 1231, 1111, 1194, 1210, 670, 576, 1297, 1323, 1249, 1267
            },
            glyphs.Select(static glyph => glyph.AdvanceX));
    }

    [Fact]
    public void PrintableAsciiKerningMatchesHarfBuzzReference()
    {
        TtfFont font = InterFontFamily.Regular;
        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape(
            "AVATAR To Wa Yo",
            font,
            font.UnitsPerEm);

        Assert.Equal(
            new ushort[] { 2, 456, 2, 411, 2, 384, 1777, 411, 790, 1777, 459, 507, 1777, 472, 790 },
            glyphs.Select(static glyph => glyph.GlyphIndex));
        Assert.Equal(
            new float[] { 1273, 1273, 1239, 1148, 1413, 1318, 576, 1162, 1228, 576, 1914, 1150, 576, 1233, 1228 },
            glyphs.Select(static glyph => glyph.AdvanceX));
    }

    [Fact]
    public void PrintableAsciiFractionFeatureMatchesHarfBuzzReference()
    {
        TtfFont font = InterFontFamily.Regular;
        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape(
            "1/2 12/25",
            font,
            font.UnitsPerEm,
            TextShapingOptions.WithFeatures(new OpenTypeFeatureSetting("frac")));

        Assert.Equal(
            new ushort[] { 1701, 1673, 1678, 1777, 1701, 1703, 1673, 1678, 1683 },
            glyphs.Select(static glyph => glyph.GlyphIndex));
        Assert.Equal(
            new float[] { 589, 393, 753, 576, 539, 783, 393, 753, 762 },
            glyphs.Select(static glyph => glyph.AdvanceX));
    }

    [Fact]
    public void VariableMarkAnchorsMatchHarfBuzzReferenceAtMidAxisInstance()
    {
        TtfFont font = InterFontFamily.GetVariableFont(537, 23);
        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape(
            "q\u0308\u0301",
            font,
            font.UnitsPerEm,
            TextShapingOptions.WithFeatures(new OpenTypeFeatureSetting("ccmp", 0)));

        Assert.Equal(new ushort[] { 849, 2704, 1770 }, glyphs.Select(static glyph => glyph.GlyphIndex));
        Assert.Equal(new[] { 1229f, 0f, 0f }, glyphs.Select(static glyph => glyph.AdvanceX));
        Assert.Equal(0f, glyphs[0].OffsetX);
        Assert.InRange(glyphs[1].OffsetX, -1215f, -1213f);
        Assert.InRange(glyphs[2].OffsetX, -835f, -833f);
        Assert.InRange(glyphs[2].OffsetY, -434f, -432f);
    }

    [Theory]
    [InlineData("a\u0308\u0301")]
    [InlineData("\U0001F636\u200D\U0001F32B\uFE0F")]
    [InlineData("\U0001F1FA\U0001F1FC")]
    public void DefaultClustersFollowExtendedGraphemeBoundaries(string text)
    {
        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape(
            text,
            InterFontFamily.Regular,
            InterFontFamily.Regular.UnitsPerEm,
            TextShapingOptions.WithFeatures(new OpenTypeFeatureSetting("ccmp", 0)));

        Assert.NotEmpty(glyphs);
        Assert.All(glyphs, static glyph => Assert.Equal(0, glyph.Cluster));
    }

    [Fact]
    public void ExplicitRightToLeftDirectionReversesVisualGlyphOrder()
    {
        IReadOnlyList<ShapedGlyph> leftToRight = OpenTypeTextShaper.Shape("abc", InterFontFamily.Regular, 32f);
        IReadOnlyList<ShapedGlyph> rightToLeft = OpenTypeTextShaper.Shape(
            "abc",
            InterFontFamily.Regular,
            32f,
            new TextShapingOptions { Direction = ShapingDirection.RightToLeft });

        Assert.Equal(leftToRight.Select(static glyph => glyph.GlyphIndex).Reverse(), rightToLeft.Select(static glyph => glyph.GlyphIndex));
        Assert.Equal(new[] { 2, 1, 0 }, rightToLeft.Select(static glyph => glyph.Cluster));
    }

    [Fact]
    public void InferredNkoDirectionIsRightToLeft()
    {
        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape(
            "\u07ca\u07cb",
            InterFontFamily.Regular,
            32f);

        Assert.Equal(new[] { 1, 0 }, glyphs.Select(static glyph => glyph.Cluster));
    }

    [Theory]
    [InlineData("\u0800\u0801", 1)] // Samaritan
    [InlineData("\u0840\u0841", 1)] // Mandaic
    [InlineData("\U00010900\U00010901", 2)] // Phoenician
    [InlineData("\U00010B00\U00010B01", 2)] // Avestan
    [InlineData("\U00010AC0\U00010AC1", 2)] // Manichaean
    [InlineData("\U0001E800\U0001E801", 2)] // Mende Kikakui
    public void InferredDirectionOfARightToLeftScriptIsRightToLeft(string text, int secondCluster)
    {
        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape(text, InterFontFamily.Regular, 32f);

        Assert.Equal(new[] { secondCluster, 0 }, glyphs.Select(static glyph => glyph.Cluster));
    }

    [Theory]
    [InlineData("\u1820\u1821")] // Mongolian
    [InlineData("\u16A0\u16A1")] // Runic
    public void InferredDirectionOfOtherScriptsIsLeftToRight(string text)
    {
        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape(text, InterFontFamily.Regular, 32f);

        Assert.Equal(new[] { 0, 1 }, glyphs.Select(static glyph => glyph.Cluster));
    }

    [Theory]
    [InlineData(ShapingDirection.TopToBottom)]
    [InlineData(ShapingDirection.BottomToTop)]
    public void TextLayoutAdvancesVerticalRunsOnTheYAxis(ShapingDirection direction)
    {
        var layout = new TextLayout(
            "AV",
            InterFontFamily.Regular,
            32f,
            shapingOptions: new TextShapingOptions { Direction = direction });

        Assert.Equal(2, layout.Glyphs.Count);
        Assert.True(layout.Glyphs[1].Position.Y > layout.Glyphs[0].Position.Y);
        Assert.True(layout.ContentSize.X > 0f);
        Assert.True(layout.ContentSize.Y > 0f);
    }

    [Theory]
    [InlineData(0x0627u, 2)]
    [InlineData(0x0628u, 3)]
    [InlineData(0x064Bu, 6)]
    [InlineData(0x1E922u, 3)]
    public void Unicode17ArabicJoiningDataMatchesExpectedTypes(
        uint codePoint,
        int expected)
    {
        Assert.Equal(expected, (int)ArabicJoiningData.GetJoiningType(codePoint));
    }

    [Fact]
    public void CanonicallyEquivalentTextShapesToTheSameGlyph()
    {
        IReadOnlyList<ShapedGlyph> composed = OpenTypeTextShaper.Shape("é", InterFontFamily.Regular, 32f);
        IReadOnlyList<ShapedGlyph> decomposed = OpenTypeTextShaper.Shape("e\u0301", InterFontFamily.Regular, 32f);

        Assert.Single(composed);
        Assert.Single(decomposed);
        Assert.Equal(composed[0].GlyphIndex, decomposed[0].GlyphIndex);
        Assert.Equal(0, decomposed[0].Cluster);
    }

    [Fact]
    public void EquivalentShapingOptionsHaveStableValueIdentity()
    {
        TextShapingOptions first = TextShapingOptions.WithFeatures(
            new OpenTypeFeatureSetting("liga", 0),
            new OpenTypeFeatureSetting("ss01", 1));
        TextShapingOptions second = TextShapingOptions.WithFeatures(
            new OpenTypeFeatureSetting("liga", 0),
            new OpenTypeFeatureSetting("ss01", 1));

        Assert.NotSame(first, second);
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());

        var layouts = new Dictionary<TextShapingOptions, string> { [first] = "retained" };
        Assert.Equal("retained", layouts[second]);
        Assert.NotEqual(
            first,
            TextShapingOptions.WithFeatures(
                new OpenTypeFeatureSetting("liga", 1),
                new OpenTypeFeatureSetting("ss01", 1)));
    }

    [Fact]
    public void RepeatedEquivalentShapingPlansKeepAllocationsBounded()
    {
        TtfFont font = InterFontFamily.Regular;
        TextShapingOptions first = TextShapingOptions.WithFeatures(
            new OpenTypeFeatureSetting("liga", 1),
            new OpenTypeFeatureSetting("kern", 1));
        TextShapingOptions second = TextShapingOptions.WithFeatures(
            new OpenTypeFeatureSetting("liga", 1),
            new OpenTypeFeatureSetting("kern", 1));

        _ = OpenTypeTextShaper.Shape("Scrolling label 123", font, 14f, first);
        _ = OpenTypeTextShaper.Shape("Scrolling label 123", font, 14f, second);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (var iteration = 0; iteration < 256; iteration++)
        {
            _ = OpenTypeTextShaper.Shape(
                "Scrolling label 123",
                font,
                14f,
                (iteration & 1) == 0 ? first : second);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(
            allocated < 2_000_000,
            $"Repeated shaping allocated {allocated:N0} bytes; cached lookup plans must not be rebuilt per run.");
    }

    [Fact]
    public void InterDesignUnitShapingMatchesNativeQualificationSignature()
    {
        using var glyphs = new ShapingBuffer(64);
        OpenTypeTextShaper.ShapeDesignUnits(
            "AVATAR",
            InterFontFamily.GetFont(500),
            TextShapingOptions.Default,
            glyphs);

        ulong hash = 1469598103934665603UL;
        static void Mix(ref ulong value, uint field)
        {
            for (int shift = 0; shift < 32; shift += 8)
            {
                value ^= (field >> shift) & 0xffU;
                value *= 1099511628211UL;
            }
        }

        Mix(ref hash, (uint)glyphs.Count);
        foreach (ref readonly ShapingGlyph glyph in glyphs.Glyphs)
        {
            Mix(ref hash, glyph.GlyphId);
            Mix(ref hash, unchecked((uint)glyph.Cluster));
            Mix(ref hash, unchecked((uint)glyph.AdvanceX));
            Mix(ref hash, unchecked((uint)glyph.AdvanceY));
            Mix(ref hash, unchecked((uint)glyph.OffsetX));
            Mix(ref hash, unchecked((uint)glyph.OffsetY));
            Mix(ref hash, (uint)glyph.Flags);
        }

        Assert.Equal(13341559627338683649UL, hash);

        using var contextual = new ShapingBuffer(64);
        OpenTypeTextShaper.ShapeDesignUnits(
            "office AV",
            InterFontFamily.GetFont(500),
            TextShapingOptions.Default,
            contextual);
        ulong contextualHash = 1469598103934665603UL;
        Mix(ref contextualHash, (uint)contextual.Count);
        foreach (ref readonly ShapingGlyph glyph in contextual.Glyphs)
        {
            Mix(ref contextualHash, glyph.GlyphId);
            Mix(ref contextualHash, unchecked((uint)glyph.Cluster));
            Mix(ref contextualHash, unchecked((uint)glyph.AdvanceX));
            Mix(ref contextualHash, unchecked((uint)glyph.AdvanceY));
            Mix(ref contextualHash, unchecked((uint)glyph.OffsetX));
            Mix(ref contextualHash, unchecked((uint)glyph.OffsetY));
            Mix(ref contextualHash, (uint)glyph.Flags);
        }
        Assert.Equal(17720644002999414799UL, contextualHash);

        using var ranged = new ShapingBuffer(64);
        CpuOpenTypeShaper.Instance.Shape(
            "office AV",
            new TtfShapingFontFace(InterFontFamily.GetFont(500)),
            new ShapingRequest(
                ShapingDirection.LeftToRight,
                new OpenTypeTag("latn"),
                features: new ShapingFeature[]
                {
                    new ShapingFeature(new OpenTypeTag("liga"), 0, 0, 6),
                    new ShapingFeature(new OpenTypeTag("kern"), 0, 7, 9)
                }),
            ranged);
        ulong rangedHash = 1469598103934665603UL;
        Mix(ref rangedHash, (uint)ranged.Count);
        foreach (ref readonly ShapingGlyph glyph in ranged.Glyphs)
        {
            Mix(ref rangedHash, glyph.GlyphId);
            Mix(ref rangedHash, unchecked((uint)glyph.Cluster));
            Mix(ref rangedHash, unchecked((uint)glyph.AdvanceX));
            Mix(ref rangedHash, unchecked((uint)glyph.AdvanceY));
            Mix(ref rangedHash, unchecked((uint)glyph.OffsetX));
            Mix(ref rangedHash, unchecked((uint)glyph.OffsetY));
            Mix(ref rangedHash, (uint)glyph.Flags);
        }
        Assert.Equal(14240206642389312925UL, rangedHash);

        using var fraction = new ShapingBuffer(64);
        OpenTypeTextShaper.ShapeDesignUnits(
            "1\u20442",
            InterFontFamily.GetFont(500),
            TextShapingOptions.Default,
            fraction);
        ulong fractionHash = 1469598103934665603UL;
        Mix(ref fractionHash, (uint)fraction.Count);
        foreach (ref readonly ShapingGlyph glyph in fraction.Glyphs)
        {
            Mix(ref fractionHash, glyph.GlyphId);
            Mix(ref fractionHash, unchecked((uint)glyph.Cluster));
            Mix(ref fractionHash, unchecked((uint)glyph.AdvanceX));
            Mix(ref fractionHash, unchecked((uint)glyph.AdvanceY));
            Mix(ref fractionHash, unchecked((uint)glyph.OffsetX));
            Mix(ref fractionHash, unchecked((uint)glyph.OffsetY));
            Mix(ref fractionHash, (uint)glyph.Flags);
        }
        Assert.Equal(13775989768008147903UL, fractionHash);
    }

    [Fact]
    public void IndicSyllableBoundariesExposeUnsafeToBreakDependencies()
    {
        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape(
            "\u0915\u094D\u0937",
            InterFontFamily.Regular,
            32f,
            new TextShapingOptions
            {
                Script = "deva",
                Direction = ShapingDirection.LeftToRight
            });

        Assert.True(glyphs.Count >= 2);
        Assert.Contains(
            glyphs.Skip(1),
            static glyph => (glyph.Flags & ShapingGlyphFlags.UnsafeToBreak) != 0);
    }

    private static TextShapingOptions Features(params string[] optional)
    {
        var features = new List<OpenTypeFeatureSetting>
        {
            new("ccmp"), new("locl"), new("rlig"), new("liga"), new("clig"),
            new("calt"), new("kern"), new("mark"), new("mkmk")
        };
        features.AddRange(optional.Select(tag => new OpenTypeFeatureSetting(tag)));
        return new TextShapingOptions { Features = features };
    }

    private static string Signature(IReadOnlyList<ShapedGlyph> glyphs) =>
        string.Join('|', glyphs.Select(glyph =>
            $"{glyph.GlyphIndex}:{glyph.AdvanceX:R}:{glyph.OffsetX:R}:{glyph.OffsetY:R}"));

    private static void AssertFeatureChanges(
        string tag,
        string sample,
        params OpenTypeFeatureSetting[] common)
    {
        IReadOnlyList<OpenTypeFeatureSetting> disabledFeatures = [.. common, new OpenTypeFeatureSetting(tag, 0)];
        IReadOnlyList<OpenTypeFeatureSetting> enabledFeatures = [.. common, new OpenTypeFeatureSetting(tag)];
        IReadOnlyList<ShapedGlyph> disabled = OpenTypeTextShaper.Shape(
            sample,
            InterFontFamily.Regular,
            32f,
            new TextShapingOptions { Features = disabledFeatures });
        IReadOnlyList<ShapedGlyph> enabled = OpenTypeTextShaper.Shape(
            sample,
            InterFontFamily.Regular,
            32f,
            new TextShapingOptions { Features = enabledFeatures });

        Assert.NotEqual(Signature(disabled), Signature(enabled));
    }

    private static TextShapingOptions FeatureOptions(string tag, bool enabled) =>
        tag switch
        {
            "case" => TextShapingOptions.WithFeatures(
                new OpenTypeFeatureSetting("calt", 0),
                new OpenTypeFeatureSetting(tag, enabled ? 1 : 0)),
            "pnum" => TextShapingOptions.WithFeatures(
                new OpenTypeFeatureSetting("tnum", enabled ? 0 : 1),
                new OpenTypeFeatureSetting(tag, enabled ? 1 : 0)),
            _ => TextShapingOptions.WithFeatures(new OpenTypeFeatureSetting(tag, enabled ? 1 : 0))
        };

    // A null offset in GSUB or GPOS says that the table is not there: a null list is empty, and a null class definition of a
    // chained context puts every glyph in class zero. The offset is not the start of the parent table.
    private const int NullOffsetScriptList = 10, NullOffsetFeatureList = 40, NullOffsetLookupList = 60, NullOffsetSubtable = 80;

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void NullLayoutListIsEmpty(int field)
    {
        byte[] gsub = CreateNullOffsetTable(lookupType: 1);
        WriteNullOffsetSingleSubstitution(gsub);
        Assert.Equal(new uint[] { 9, 2 }, ShapeNullOffsetTable(gsub));

        WriteU16(gsub, field, 0);

        Assert.Equal(new uint[] { 1, 2 }, ShapeNullOffsetTable(gsub));
    }

    [Fact]
    public void FontWithoutTheRequestedScriptHasNoFeatures()
    {
        byte[] gsub = CreateNullOffsetTable(lookupType: 1, script: "grek");
        WriteNullOffsetSingleSubstitution(gsub);

        Assert.Equal(new uint[] { 1, 2 }, ShapeNullOffsetTable(gsub));
    }

    // "Glyph 1 before a glyph of the class is replaced": without a lookahead class definition, that class is zero.
    [Theory]
    [InlineData(0, 9)]
    [InlineData(1, 1)]
    public void NullChainedContextClassDefinitionPutsEveryGlyphInClassZero(int nextClass, uint first)
    {
        byte[] gsub = CreateNullOffsetTable(lookupType: 6);
        const int input = NullOffsetSubtable + 16, coverage = input + 10, set = coverage + 6;
        WriteU16s(gsub, NullOffsetSubtable, 2, coverage - NullOffsetSubtable, 0, input - NullOffsetSubtable, 0, 2, 0,
            set - NullOffsetSubtable);
        WriteU16s(gsub, input, 2, 1, 1, 1, 1); // glyph 1 has class 1
        WriteU16s(gsub, coverage, 1, 1, 1);
        WriteU16s(gsub, set, 1, 4, 0, 1, 1, nextClass, 1, 0, 1); // one rule: nothing before, itself, the next one; lookup 1
        // Read as a class definition, the subtable itself would put glyph 2 in class 1.
        int count = coverage - NullOffsetSubtable;
        for (int range = 0; range < count; range++)
        {
            if (NullOffsetSubtable + 4 + range * 6 >= set + 18)
            {
                WriteU16s(gsub, NullOffsetSubtable + 4 + range * 6, 0, 0xFFFF, 1);
            }
        }

        Assert.Equal(new[] { first, 2u }, ShapeNullOffsetTable(gsub));
    }

    // Noto fonts with a null LookupList or FeatureList offset (Rejang, Phags-pa) and with null class definitions in chained
    // contexts (Lepcha), under the SIL Open Font License 1.1. They come from one commit of the archived Noto repository and are
    // verified by SHA-256. Each glyph is its id, advance, x offset and y offset (up) in font units, as HarfBuzz 15.0.0 gives them.
    [Theory]
    [InlineData("NotoSansRejang-Regular.ttf", "d4692c20ee33dadb2d1187dd2a6022e087dec011ccef869ab6553ff5771fb6fe",
        "\uA93D\uA94B\uA931\uA951\uA93E",
        new[] { 18, 651, 0, 0, 32, 0, -695, 29, 6, 458, 0, 0, 38, 0, -478, 0, 19, 709, 0, 0 })]
    [InlineData("NotoSansPhagsPa-Regular.ttf", "dc6975773e7c2707d36cd1018ec1c93a396a19d68ae484360b551ec5157dac2d",
        "\uA873\uA84E\uA865\uA846\uA854",
        new[] { 271, 563, 0, 0, 299, 823, 0, 0, 212, 658, 0, 0, 115, 748, 0, 0, 101, 635, 0, 0 })]
    [InlineData("NotoSansLepcha-Regular.ttf", "6019ed0497ddf6d07bd9310976e591898f46ea3f4a45782b6e3e901ab3a53bdc",
        "\u1C1B\u1C36\u1C03\u1C46\u1C1C",
        new[] { 77, 509, 0, 0, 136, 0, -244, 0, 32, 933, 0, 0, 118, 591, 0, 0, 55, 975, 0, 0 })]
    public async Task NotoFontWithNullOffsetsShapesLikeTheReference(string file, string sha256, string text, int[] expected)
    {
        byte[]? bytes = await TryGetPinnedNotoFontAsync(file, sha256);
        if (bytes is null) return;
        var font = new TtfFont(bytes);

        IReadOnlyList<ShapedGlyph> glyphs = OpenTypeTextShaper.Shape(text, font, font.UnitsPerEm);

        var actual = new List<int>();
        foreach (ShapedGlyph glyph in glyphs)
        {
            actual.Add(glyph.GlyphIndex);
            actual.Add((int)MathF.Round(glyph.AdvanceX));
            actual.Add((int)MathF.Round(glyph.OffsetX));
            actual.Add(-(int)MathF.Round(glyph.OffsetY));
        }
        Assert.Equal(expected, actual);
    }

    private static readonly HttpClient s_pinnedNotoFontClient = new() { Timeout = TimeSpan.FromSeconds(60) };

    // The font, from a copy this machine already verified or from the network. A wrong SHA-256 always fails; an
    // offline network error returns null (matching the C++ test's skip behavior when no network is available).
    private static async Task<byte[]?> TryGetPinnedNotoFontAsync(string file, string sha256)
    {
        string directory = Path.Combine(Path.GetTempPath(), "progpu-test-fonts");
        string path = Path.Combine(directory, sha256 + "-" + file);
        if (File.Exists(path))
        {
            byte[] cached = await File.ReadAllBytesAsync(path);
            if (HasSha256(cached, sha256)) return cached;
        }

        byte[] data;
        try
        {
            data = await s_pinnedNotoFontClient.GetByteArrayAsync(
                "https://raw.githubusercontent.com/notofonts/noto-fonts/e5cd8aa735ff2194dd8fbd503b7cd0a5a4404deb/hinted/" + file);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Console.WriteLine($"Skipping NotoFontWithNullOffsetsShapesLikeTheReference({file}): network unavailable ({ex.Message}).");
            return null;
        }
        Assert.True(HasSha256(data, sha256), file + " does not have the pinned SHA-256.");
        Directory.CreateDirectory(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(temporary, data);
        File.Move(temporary, path, overwrite: true);
        return data;
    }

    private static bool HasSha256(byte[] data, string sha256) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).Equals(sha256, StringComparison.OrdinalIgnoreCase);

    // One script with one feature, which turns lookup 0 on. Lookup 1 replaces glyph 1 with glyph 9.
    private static byte[] CreateNullOffsetTable(int lookupType, string script = "DFLT")
    {
        var data = new byte[440];
        WriteU16s(data, 0, 1, 0, NullOffsetScriptList, NullOffsetFeatureList, NullOffsetLookupList);
        WriteU16s(data, NullOffsetScriptList, 1);
        System.Text.Encoding.ASCII.GetBytes(script, data.AsSpan(NullOffsetScriptList + 2));
        WriteU16s(data, NullOffsetScriptList + 6, 8, 4, 0, 0, 0xFFFF, 1, 0);
        WriteU16s(data, NullOffsetFeatureList, 1);
        System.Text.Encoding.ASCII.GetBytes("liga", data.AsSpan(NullOffsetFeatureList + 2));
        WriteU16s(data, NullOffsetFeatureList + 6, 8, 0, 1, 0);
        WriteU16s(data, NullOffsetLookupList, 2, 6, 320);
        WriteU16s(data, NullOffsetLookupList + 6, lookupType, 0, 1, NullOffsetSubtable - NullOffsetLookupList - 6);
        WriteU16s(data, NullOffsetLookupList + 320, 1, 0, 1, 8, 2, 8, 1, 9);
        WriteU16s(data, NullOffsetLookupList + 336, 1, 1, 1);
        return data;
    }

    private static void WriteNullOffsetSingleSubstitution(byte[] data) =>
        WriteU16s(data, NullOffsetSubtable, 2, 8, 1, 9, 1, 1, 1);

    private static uint[] ShapeNullOffsetTable(byte[] gsub)
    {
        // Ten glyphs; 'a' is glyph 1 and 'b' is glyph 2.
        var metrics = new byte[4 * 2 + 8 * 2];
        WriteU16s(metrics, 0, 500, 0, 500, 0);
        var cmap = new byte[12 + 32];
        WriteU16s(cmap, 0, 0, 1, 3, 1, 0, 12);
        WriteU16s(cmap, 12, 4, 32, 0, 4, 4, 1, 0, 'b', 0xFFFF, 0, 'a', 0xFFFF, 0x10000 + 1 - 'a', 1, 0, 0);
        var font = new TtfFont(SfntFontFaceTests.BuildSfntWithTables(
            ("head", SfntFontFaceTests.BuildHeadTable()),
            ("hhea", SfntFontFaceTests.BuildHheaTable()),
            ("maxp", SfntFontFaceTests.BuildMaxpTable(10)),
            ("hmtx", metrics),
            ("cmap", cmap),
            ("loca", SfntFontFaceTests.BuildLocaTable(10)),
            ("glyf", SfntFontFaceTests.BuildGlyfTable()),
            ("GSUB", gsub)));
        Assert.Equal(1, font.GetGlyphIndex('a'));
        Assert.Equal(2, font.GetGlyphIndex('b'));
        return OpenTypeTextShaper.Shape("ab", font, 16f).Select(static glyph => (uint)glyph.GlyphIndex).ToArray();
    }

    private static void WriteU16(byte[] data, int offset, int value) =>
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), checked((ushort)value));

    private static void WriteU16s(byte[] data, int offset, params int[] values)
    {
        for (var index = 0; index < values.Length; index++) WriteU16(data, offset + index * 2, values[index]);
    }
}

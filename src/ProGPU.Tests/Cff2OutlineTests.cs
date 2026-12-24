using System.Numerics;
using ProGPU.Text;
using ProGPU.Vector;
using Xunit;

namespace ProGPU.Tests;

// CFF2 outlines (variable OpenType fonts, such as Android's NotoSansCJK-Regular.ttc) read as their default instance.
public sealed class Cff2OutlineTests
{
    [Fact]
    public void TtfFontReadsCff2OutlineAsDefaultInstance()
    {
        var font = new TtfFont(BuildCff2Font());
        ushort glyphIndex = font.GetGlyphIndex('A');
        PathGeometry? outline = font.GetGlyphOutline(glyphIndex);

        Assert.False(font.HasTrueTypeOutlines);
        Assert.True(font.HasCffOutlines);
        Assert.Equal((ushort)1, glyphIndex);
        Assert.NotNull(outline);
        PathFigure figure = Assert.Single(outline!.Figures);
        // The blend keeps the default 100 and drops the two region deltas; vsindex changes no point.
        Assert.Equal(new Vector2(100, 0), figure.StartPoint);
        Assert.Equal(
            new[] { new Vector2(400, 0), new Vector2(400, 700), new Vector2(100, 700) },
            figure.Segments.Select(static segment => Assert.IsType<LineSegment>(segment).Point).ToArray());
        Assert.Null(font.GetGlyphOutline(0));
    }

    [Fact]
    public void TtfFontAcceptsCff2NullItemVariationDataOffsetAndRejectsMissingFdSelectForMultipleFds()
    {
        // A NULL (0) ItemVariationData offset contributes 0 regions instead of reading the store header.
        byte[] nullVarStoreFont = BuildSfnt(
            ("head", BuildHead()),
            ("hhea", BuildHhea(2)),
            ("maxp", BuildMaxp(2)),
            ("hmtx", BuildHmtx(2)),
            ("cmap", BuildCmap()),
            ("CFF2", BuildCff2TableWithNullVariationEntry()));
        var font = new TtfFont(nullVarStoreFont);
        PathGeometry? outline = font.GetGlyphOutline(font.GetGlyphIndex('A'));
        Assert.NotNull(outline);
        PathFigure figure = Assert.Single(outline!.Figures);
        Assert.Equal(new Vector2(100, 0), figure.StartPoint);

        // Multiple Font DICTs without FDSelect violates OpenType CFF2 and must fail closed.
        byte[] multiFdNoSelectFont = BuildSfnt(
            ("head", BuildHead()),
            ("hhea", BuildHhea(2)),
            ("maxp", BuildMaxp(2)),
            ("hmtx", BuildHmtx(2)),
            ("cmap", BuildCmap()),
            ("CFF2", BuildCff2TableWithTwoFontDictsAndNoFdSelect()));
        var badFont = new TtfFont(multiFdNoSelectFont);
        Assert.Null(badFont.GetGlyphOutline(badFont.GetGlyphIndex('A')));
    }

    private static byte[] BuildCff2TableWithNullVariationEntry()
    {
        const int headerSize = 5;
        const int topDictSize = 19;
        const int globalSubrsOffset = headerSize + topDictSize;
        const int variationStoreOffset = globalSubrsOffset + 4;
        // 1 ItemVariationData offset = 0 (NULL -> 0 regions).
        byte[] store = [0, 1, .. U32(12), 0, 1, .. U32(0), 0, 1, 0, 0];
        byte[] variationStore = [.. U16(store.Length), .. store];
        int charStringsOffset = variationStoreOffset + variationStore.Length;
        byte[] glyph =
        [
            239, 140, 16, // 100 1 blend (0 regions -> 0 deltas popped, keeps 100)
            139, 21,      // 0 rmoveto
            247, 192, 6,  // 300 hlineto
            249, 80, 7,   // 700 vlineto
        ];
        byte[] charStrings = BuildIndex([], glyph);
        int fdArrayOffset = charStringsOffset + charStrings.Length;
        byte[] privateDict = [139, 22];
        int privateOffset = fdArrayOffset + 7 + 11;
        byte[] fontDict = [.. Int(privateDict.Length), .. Int(privateOffset), 18];
        byte[] fdArray = BuildIndex(fontDict);
        byte[] topDict = [.. Int(charStringsOffset), 17, .. Int(fdArrayOffset), 12, 36, .. Int(variationStoreOffset), 24];
        return [2, 0, headerSize, 0, topDictSize, .. topDict, 0, 0, 0, 0, .. variationStore, .. charStrings, .. fdArray, .. privateDict];
    }

    private static byte[] BuildCff2TableWithTwoFontDictsAndNoFdSelect()
    {
        const int headerSize = 5;
        const int topDictSize = 19;
        const int globalSubrsOffset = headerSize + topDictSize;
        const int variationStoreOffset = globalSubrsOffset + 4;
        byte[] variationStore = BuildVariationStore();
        int charStringsOffset = variationStoreOffset + variationStore.Length;
        byte[] glyph = [239, 139, 21, 247, 192, 6];
        byte[] charStrings = BuildIndex([], glyph);
        int fdArrayOffset = charStringsOffset + charStrings.Length;
        byte[] privateDict = [139, 22];
        byte[] fdArray = BuildIndex([.. Int(privateDict.Length), .. Int(0), 18], [.. Int(privateDict.Length), .. Int(0), 18]);
        byte[] topDict = [.. Int(charStringsOffset), 17, .. Int(fdArrayOffset), 12, 36, .. Int(variationStoreOffset), 24];
        return [2, 0, headerSize, 0, topDictSize, .. topDict, 0, 0, 0, 0, .. variationStore, .. charStrings, .. fdArray, .. privateDict];
    }

    private static byte[] BuildCff2Font() =>
        BuildSfnt(
            ("head", BuildHead()),
            ("hhea", BuildHhea(2)),
            ("maxp", BuildMaxp(2)),
            ("hmtx", BuildHmtx(2)),
            ("cmap", BuildCmap()),
            ("CFF2", BuildCff2Table()));

    // header | Top DICT | Global Subr INDEX | VariationStore | CharStrings INDEX | FDArray INDEX | Private DICT
    private static byte[] BuildCff2Table()
    {
        const int headerSize = 5;
        const int topDictSize = 19; // three 5-byte integers and their operators (1 + 2 + 1 bytes)
        const int globalSubrsOffset = headerSize + topDictSize;
        const int variationStoreOffset = globalSubrsOffset + 4;
        byte[] variationStore = BuildVariationStore();
        int charStringsOffset = variationStoreOffset + variationStore.Length;

        byte[] glyph =
        [
            239, 146, 148, 140, 16, // 100 7 9 1 blend -> 100
            139, 21,                // 0 rmoveto
            247, 192, 6,            // 300 hlineto
            249, 80, 7,             // 700 vlineto
            251, 192, 6,            // -300 hlineto
            139, 15,                // 0 vsindex; the charstring ends without endchar
        ];
        byte[] charStrings = BuildIndex([], glyph);
        int fdArrayOffset = charStringsOffset + charStrings.Length;
        byte[] privateDict = [139, 22]; // 0 vsindex
        int privateOffset = fdArrayOffset + 7 + 11;
        byte[] fontDict = [.. Int(privateDict.Length), .. Int(privateOffset), 18];
        byte[] fdArray = BuildIndex(fontDict);

        byte[] topDict = [.. Int(charStringsOffset), 17, .. Int(fdArrayOffset), 12, 36, .. Int(variationStoreOffset), 24];
        Assert.Equal(topDictSize, topDict.Length);
        Assert.Equal(privateOffset, fdArrayOffset + fdArray.Length);

        return
        [
            2, 0, headerSize, 0, topDictSize,
            .. topDict,
            0, 0, 0, 0, // an empty Global Subr INDEX
            .. variationStore,
            .. charStrings,
            .. fdArray,
            .. privateDict,
        ];
    }

    // A length, then an ItemVariationStore with one axis, two regions and one ItemVariationData using both.
    private static byte[] BuildVariationStore()
    {
        byte[] regionList = [0, 1, 0, 2, .. Region(), .. Region()];
        byte[] itemData = [0, 0, 0, 0, 0, 2, 0, 0, 0, 1];
        int regionListOffset = 12;
        int itemDataOffset = regionListOffset + regionList.Length;
        byte[] store = [0, 1, .. U32(regionListOffset), 0, 1, .. U32(itemDataOffset), .. regionList, .. itemData];
        return [.. U16(store.Length), .. store];

        static byte[] Region() => [0, 0, 0x40, 0, 0x40, 0]; // start 0, peak 1, end 1 (F2DOT14)
    }

    // A CFF2 INDEX: 32-bit count, 1-byte offsets.
    private static byte[] BuildIndex(params byte[][] items)
    {
        var bytes = new List<byte>(U32(items.Length)) { 1 };
        int offset = 1;
        bytes.Add((byte)offset);
        foreach (byte[] item in items)
        {
            offset += item.Length;
            bytes.Add(checked((byte)offset));
        }
        foreach (byte[] item in items) bytes.AddRange(item);
        return bytes.ToArray();
    }

    private static byte[] Int(int value) => [29, .. U32(value)];

    private static byte[] U16(int value) => [(byte)(value >> 8), (byte)value];

    private static byte[] U32(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] BuildHead()
    {
        var table = new byte[54];
        U32(0x00010000).CopyTo(table, 0);
        U16(1000).CopyTo(table, 18);
        return table;
    }

    private static byte[] BuildHhea(int glyphCount)
    {
        var table = new byte[36];
        U16(800).CopyTo(table, 4);
        U16(-200).CopyTo(table, 6);
        U16(glyphCount).CopyTo(table, 34);
        return table;
    }

    private static byte[] BuildMaxp(int glyphCount) => [0, 0, 0x50, 0, .. U16(glyphCount)];

    private static byte[] BuildHmtx(int glyphCount) =>
        Enumerable.Range(0, glyphCount).SelectMany(static _ => new byte[] { 2, 88, 0, 0 }).ToArray();

    // Format 12 (Windows, UCS-4): 'A' -> glyph 1.
    private static byte[] BuildCmap() =>
    [
        0, 0, 0, 1, 0, 3, 0, 10, .. U32(12),
        0, 12, 0, 0, .. U32(28), .. U32(0), .. U32(1),
        .. U32('A'), .. U32('A'), .. U32(1),
    ];

    private static byte[] BuildSfnt(params (string Tag, byte[] Data)[] tables)
    {
        var bytes = new List<byte> { 0x4F, 0x54, 0x54, 0x4F };
        bytes.AddRange(U16(tables.Length));
        bytes.AddRange(new byte[6]);
        int offset = 12 + tables.Length * 16;
        foreach ((string tag, byte[] data) in tables)
        {
            bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(tag));
            bytes.AddRange(U32(0));
            bytes.AddRange(U32(offset));
            bytes.AddRange(U32(data.Length));
            offset += data.Length;
        }
        foreach ((_, byte[] data) in tables) bytes.AddRange(data);
        return bytes.ToArray();
    }
}

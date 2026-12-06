using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using ProGPU.Text.Shaping;

namespace ProGPU.Text;

/// <summary>
/// Zero-allocation printable-ASCII fast path for <see cref="CpuOpenTypeShaper"/>,
/// mirroring C++ <c>plain_ascii_fast</c> (PR #517). Every single-glyph entry and
/// lazy pair-kerning delta is validated directly against <see cref="OpenTypeTextShaper"/>
/// so output is bit-for-bit identical to full OpenType shaping.
/// </summary>
internal static class PlainAsciiFastShaper
{
    private const uint FirstCp = 0x20u;
    private const uint LastCp = 0x7Eu;
    private const int AsciiCount = (int)(LastCp - FirstCp + 1u);
    private const int PairUnprobed = int.MinValue;
    private const int PairComplex = int.MinValue + 1;

    private static readonly OpenTypeTag LatinScript = new("latn");
    private static readonly OpenTypeTag DfltScript = new("DFLT");

    private static readonly uint[] DefaultGsubTags =
    [
        Tag("ccmp"), Tag("locl"), Tag("liga"), Tag("clig"), Tag("calt"),
        Tag("rlig"), Tag("rclt"), Tag("rvrn"), Tag("ltra"), Tag("ltrm"),
        Tag("rand")
    ];

    private static readonly uint[] DefaultGposTags =
    [
        Tag("kern"), Tag("dist"), Tag("mark"), Tag("mkmk"), Tag("curs"),
        Tag("abvm"), Tag("blwm")
    ];

    private static readonly ConditionalWeakTable<TtfFont, FontCache> s_cache = new();

    public static bool TryShape(
        ReadOnlySpan<char> text,
        TtfFont font,
        in ShapingRequest request,
        ShapingBuffer buffer)
    {
        if (request.Direction is not (ShapingDirection.LeftToRight or ShapingDirection.Unspecified) ||
            !request.Features.IsEmpty ||
            !request.PreContext.IsEmpty ||
            !request.PostContext.IsEmpty ||
            !string.IsNullOrEmpty(request.Language) ||
            (request.Flags & (ShapingBufferFlags.ProduceUnsafeToConcat |
                              ShapingBufferFlags.ProduceSafeToInsertTatweel |
                              ShapingBufferFlags.Verify)) != 0 ||
            (request.Script != OpenTypeTag.DefaultScript &&
             request.Script != LatinScript &&
             request.Script != DfltScript))
        {
            return false;
        }

        if (text.IsEmpty)
        {
            buffer.Clear();
            return true;
        }

        if (!ScanPrintableAscii(text, out bool hasLatin))
        {
            return false;
        }

        bool useLatin = request.Script == LatinScript ||
            (request.Script == OpenTypeTag.DefaultScript && hasLatin);
        PlainAsciiTable? table = s_cache.GetValue(font, static f => new FontCache(f)).GetTable(useLatin);
        if (table is null || !table.Usable)
        {
            return false;
        }

        return table.TryShape(text, buffer);
    }

    public static bool TryShape(
        ReadOnlySpan<char> text,
        TtfFont font,
        TextShapingOptions options,
        ShapingBuffer buffer)
    {
        if (!TryResolveTable(text, font, options, out PlainAsciiTable? table))
        {
            return false;
        }

        if (text.IsEmpty)
        {
            buffer.Clear();
            return true;
        }

        return table is not null && table.TryShape(text, buffer);
    }

    public static bool TryShapeScaled(
        ReadOnlySpan<char> text,
        TtfFont font,
        float fontSize,
        TextShapingOptions options,
        out ShapedGlyph[] result)
    {
        result = Array.Empty<ShapedGlyph>();
        if (!TryResolveTable(text, font, options, out PlainAsciiTable? table))
        {
            return false;
        }

        if (text.IsEmpty)
        {
            return true;
        }

        if (table is null)
        {
            return false;
        }

        float scale = fontSize / font.UnitsPerEm;
        return table.TryShapeScaled(text, scale, out result);
    }

    private static bool TryResolveTable(
        ReadOnlySpan<char> text,
        TtfFont font,
        TextShapingOptions options,
        out PlainAsciiTable? table)
    {
        table = null;
        if (options.Direction is not (ShapingDirection.LeftToRight or ShapingDirection.Unspecified) ||
            !string.IsNullOrEmpty(options.Language) ||
            !ReferenceEquals(options.Features, TextShapingOptions.DefaultFeatures) ||
            (options.ExplicitFeatureTags is { Count: > 0 }) ||
            !options.RangedFeatures.IsEmpty ||
            options.BaseFeatures is not null ||
            (options.BufferFlags & (ShapingBufferFlags.ProduceUnsafeToConcat |
                                    ShapingBufferFlags.ProduceSafeToInsertTatweel |
                                    ShapingBufferFlags.Verify)) != 0)
        {
            return false;
        }

        string? requestedScript = options.Script;
        if (requestedScript is not null &&
            !string.Equals(requestedScript, "latn", StringComparison.Ordinal) &&
            !string.Equals(requestedScript, "DFLT", StringComparison.Ordinal))
        {
            return false;
        }

        if (text.IsEmpty)
        {
            return true;
        }

        if (!ScanPrintableAscii(text, out bool hasLatin))
        {
            return false;
        }

        bool useLatin = requestedScript is null
            ? hasLatin
            : string.Equals(requestedScript, "latn", StringComparison.Ordinal);
        PlainAsciiTable? resolved = s_cache.GetValue(font, static f => new FontCache(f)).GetTable(useLatin);
        if (resolved is null || !resolved.Usable)
        {
            return false;
        }

        table = resolved;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ScanPrintableAscii(ReadOnlySpan<char> text, out bool hasLatin)
    {
        bool latin = false;
        for (int i = 0; i < text.Length; i++)
        {
            uint ch = text[i];
            if (ch < FirstCp || ch > LastCp)
            {
                hasLatin = false;
                return false;
            }
            if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z'))
            {
                latin = true;
            }
        }
        hasLatin = latin;
        return true;
    }

    private static uint Tag(string s) =>
        ((uint)s[0] << 24) | ((uint)s[1] << 16) | ((uint)s[2] << 8) | s[3];

    private sealed class FontCache
    {
        private readonly TtfFont _font;
        private readonly object _lock = new();
        private PlainAsciiTable? _dfltTable;
        private PlainAsciiTable? _latinTable;

        public FontCache(TtfFont font) => _font = font;

        public PlainAsciiTable? GetTable(bool useLatin)
        {
            if (useLatin)
            {
                PlainAsciiTable? existing = Volatile.Read(ref _latinTable);
                if (existing is not null) return existing;
                lock (_lock)
                {
                    return _latinTable ??= new PlainAsciiTable(_font, "latn");
                }
            }

            {
                PlainAsciiTable? existing = Volatile.Read(ref _dfltTable);
                if (existing is not null) return existing;
                lock (_lock)
                {
                    return _dfltTable ??= new PlainAsciiTable(_font, "DFLT");
                }
            }
        }
    }

    private struct GlyphEntry
    {
        public uint GlyphId;
        public ShapingGlyphFlags Flags;
        public int AdvanceX;
        public int OffsetX;
        public int OffsetY;
        public bool Complex;
    }

    private sealed class PlainAsciiTable
    {
        private readonly TtfFont _font;
        private readonly TextShapingOptions _probeOptions;
        private readonly GlyphEntry[] _entries = new GlyphEntry[AsciiCount];
        private readonly int[] _pairKern;
        private readonly byte[] _pairRightFlags;
        private readonly bool _hasPairPositioning;
        private readonly object _probeLock = new();

        public bool Usable { get; }

        public PlainAsciiTable(TtfFont font, string effectiveScript)
        {
            _font = font;
            _probeOptions = new TextShapingOptions
            {
                Script = effectiveScript,
                Direction = ShapingDirection.LeftToRight
            };

            if (font.HasActiveFontVariations)
            {
                Usable = false;
                _pairKern = Array.Empty<int>();
                _pairRightFlags = Array.Empty<byte>();
                return;
            }

            uint[] asciiGids = new uint[AsciiCount];
            bool[] complex = new bool[AsciiCount];
            for (int i = 0; i < AsciiCount; i++)
            {
                asciiGids[i] = font.GetGlyphIndex(FirstCp + (uint)i);
            }

            bool hasPairPos = font.TryGetTable("kern", out _);
            if (font.TryGetTable("GSUB", out ReadOnlyMemory<byte> gsubMem))
            {
                if (!InspectGsub(gsubMem.Span, asciiGids, complex))
                {
                    Usable = false;
                    _pairKern = Array.Empty<int>();
                    _pairRightFlags = Array.Empty<byte>();
                    return;
                }
            }

            if (font.TryGetTable("GPOS", out ReadOnlyMemory<byte> gposMem))
            {
                if (!InspectGpos(gposMem.Span, asciiGids, complex, ref hasPairPos))
                {
                    Usable = false;
                    _pairKern = Array.Empty<int>();
                    _pairRightFlags = Array.Empty<byte>();
                    return;
                }
            }

            using var probeBuf = new ShapingBuffer(8);
            bool anyEligible = false;
            for (int i = 0; i < AsciiCount; i++)
            {
                if (complex[i])
                {
                    _entries[i].Complex = true;
                    continue;
                }

                string single = ((char)(FirstCp + i)).ToString();
                OpenTypeTextShaper.ShapeDesignUnitsCore(single, font, _probeOptions, probeBuf);
                if (probeBuf.Count != 1)
                {
                    _entries[i].Complex = true;
                    continue;
                }

                ShapingGlyph g = probeBuf[0];
                if (g.AdvanceY != 0)
                {
                    _entries[i].Complex = true;
                    continue;
                }

                _entries[i] = new GlyphEntry
                {
                    GlyphId = g.GlyphId,
                    Flags = g.Flags,
                    AdvanceX = g.AdvanceX,
                    OffsetX = g.OffsetX,
                    OffsetY = g.OffsetY,
                    Complex = false
                };
                anyEligible = true;
            }

            _hasPairPositioning = hasPairPos;
            if (anyEligible && hasPairPos)
            {
                _pairKern = new int[AsciiCount * AsciiCount];
                Array.Fill(_pairKern, PairUnprobed);
                _pairRightFlags = new byte[AsciiCount * AsciiCount];
            }
            else
            {
                _pairKern = Array.Empty<int>();
                _pairRightFlags = Array.Empty<byte>();
            }

            Usable = anyEligible;
        }

        public bool TryShape(ReadOnlySpan<char> text, ShapingBuffer buffer)
        {
            int len = text.Length;
            GlyphEntry[] entries = _entries;

            for (int i = 0; i < len; i++)
            {
                if (entries[text[i] - FirstCp].Complex)
                {
                    return false;
                }
            }

            if (_hasPairPositioning && len > 1)
            {
                int[] pairKern = _pairKern;
                for (int i = 0; i < len - 1; i++)
                {
                    int left = text[i] - (int)FirstCp;
                    int right = text[i + 1] - (int)FirstCp;
                    int idx = left * AsciiCount + right;
                    int k = Volatile.Read(ref pairKern[idx]);
                    if (k == PairUnprobed)
                    {
                        k = ProbePair(left, right);
                    }
                    if (k == PairComplex)
                    {
                        return false;
                    }
                }
            }

            buffer.Clear();
            buffer.EnsureCapacity(len);
            for (int i = 0; i < len; i++)
            {
                uint cp = text[i];
                int slot = (int)(cp - FirstCp);
                ref readonly GlyphEntry entry = ref entries[slot];
                int advX = entry.AdvanceX;
                ShapingGlyphFlags flags = entry.Flags;

                if (_hasPairPositioning)
                {
                    if (i + 1 < len)
                    {
                        int nextSlot = text[i + 1] - (int)FirstCp;
                        int delta = Volatile.Read(ref _pairKern[slot * AsciiCount + nextSlot]);
                        advX += delta;
                    }
                    if (i > 0)
                    {
                        int prevSlot = text[i - 1] - (int)FirstCp;
                        flags |= (ShapingGlyphFlags)Volatile.Read(ref _pairRightFlags[prevSlot * AsciiCount + slot]);
                    }
                }

                buffer.Append(new ShapingGlyph
                {
                    GlyphId = entry.GlyphId,
                    CodePoint = cp,
                    Cluster = i,
                    Flags = flags,
                    AdvanceX = advX,
                    AdvanceY = 0,
                    OffsetX = entry.OffsetX,
                    OffsetY = entry.OffsetY
                });
            }

            return true;
        }

        public bool TryShapeScaled(ReadOnlySpan<char> text, float scale, out ShapedGlyph[] result)
        {
            result = Array.Empty<ShapedGlyph>();
            int len = text.Length;
            GlyphEntry[] entries = _entries;

            for (int i = 0; i < len; i++)
            {
                if (entries[text[i] - FirstCp].Complex)
                {
                    return false;
                }
            }

            if (_hasPairPositioning && len > 1)
            {
                int[] pairKern = _pairKern;
                for (int i = 0; i < len - 1; i++)
                {
                    int left = text[i] - (int)FirstCp;
                    int right = text[i + 1] - (int)FirstCp;
                    int idx = left * AsciiCount + right;
                    int k = Volatile.Read(ref pairKern[idx]);
                    if (k == PairUnprobed)
                    {
                        k = ProbePair(left, right);
                    }
                    if (k == PairComplex)
                    {
                        return false;
                    }
                }
            }

            var output = new ShapedGlyph[len];
            for (int i = 0; i < len; i++)
            {
                uint cp = text[i];
                int slot = (int)(cp - FirstCp);
                ref readonly GlyphEntry entry = ref entries[slot];
                int advX = entry.AdvanceX;
                ShapingGlyphFlags flags = entry.Flags;

                if (_hasPairPositioning)
                {
                    if (i + 1 < len)
                    {
                        int nextSlot = text[i + 1] - (int)FirstCp;
                        advX += Volatile.Read(ref _pairKern[slot * AsciiCount + nextSlot]);
                    }
                    if (i > 0)
                    {
                        int prevSlot = text[i - 1] - (int)FirstCp;
                        flags |= (ShapingGlyphFlags)Volatile.Read(ref _pairRightFlags[prevSlot * AsciiCount + slot]);
                    }
                }

                output[i] = new ShapedGlyph(
                    (ushort)entry.GlyphId,
                    i,
                    cp,
                    advX * scale,
                    0f,
                    entry.OffsetX * scale,
                    entry.OffsetY * scale,
                    flags);
            }

            result = output;
            return true;
        }

        private int ProbePair(int left, int right)
        {
            int idx = left * AsciiCount + right;
            lock (_probeLock)
            {
                int existing = _pairKern[idx];
                if (existing != PairUnprobed) return existing;

                string pair = string.Create(2, (left, right), static (span, state) =>
                {
                    span[0] = (char)(FirstCp + state.left);
                    span[1] = (char)(FirstCp + state.right);
                });
                using var probeBuf = new ShapingBuffer(4);
                OpenTypeTextShaper.ShapeDesignUnitsCore(pair, _font, _probeOptions, probeBuf);
                ref readonly GlyphEntry l = ref _entries[left];
                ref readonly GlyphEntry r = ref _entries[right];

                if (probeBuf.Count != 2 ||
                    probeBuf[0].GlyphId != l.GlyphId ||
                    probeBuf[1].GlyphId != r.GlyphId ||
                    probeBuf[0].AdvanceY != 0 ||
                    probeBuf[1].AdvanceY != 0 ||
                    probeBuf[0].OffsetX != l.OffsetX ||
                    probeBuf[0].OffsetY != l.OffsetY ||
                    probeBuf[1].OffsetX != r.OffsetX ||
                    probeBuf[1].OffsetY != r.OffsetY ||
                    probeBuf[1].AdvanceX != r.AdvanceX ||
                    probeBuf[0].Flags != l.Flags)
                {
                    Volatile.Write(ref _pairKern[idx], PairComplex);
                    return PairComplex;
                }

                int delta = probeBuf[0].AdvanceX - l.AdvanceX;
                if (delta == PairUnprobed || delta == PairComplex)
                {
                    Volatile.Write(ref _pairKern[idx], PairComplex);
                    return PairComplex;
                }

                Volatile.Write(ref _pairRightFlags[idx], (byte)((uint)probeBuf[1].Flags & 0xFFu));
                Volatile.Write(ref _pairKern[idx], delta);
                return delta;
            }
        }

        private static bool ReadU16(ReadOnlySpan<byte> data, int off, out ushort value)
        {
            if ((uint)off + 2u > (uint)data.Length)
            {
                value = 0;
                return false;
            }
            value = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(off, 2));
            return true;
        }

        private static bool ReadU32(ReadOnlySpan<byte> data, int off, out uint value)
        {
            if ((uint)off + 4u > (uint)data.Length)
            {
                value = 0;
                return false;
            }
            value = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(off, 4));
            return true;
        }

        private static bool IsAsciiGlyph(uint gid, uint[] asciiGids)
        {
            if (gid == 0u) return false;
            for (int i = 0; i < AsciiCount; i++)
            {
                if (asciiGids[i] == gid) return true;
            }
            return false;
        }

        private static bool CountCoverageAsciiHits(ReadOnlySpan<byte> table, int covOff, uint[] asciiGids, out int hits)
        {
            hits = 0;
            if (!ReadU16(table, covOff, out ushort format)) return false;
            if (format == 1)
            {
                if (!ReadU16(table, covOff + 2, out ushort glyphCount)) return false;
                int start = covOff + 4;
                if ((long)start + glyphCount * 2L > table.Length) return false;
                for (int i = 0; i < glyphCount; i++)
                {
                    ushort gid = BinaryPrimitives.ReadUInt16BigEndian(table.Slice(start + i * 2, 2));
                    for (int slot = 0; slot < AsciiCount; slot++)
                    {
                        if (asciiGids[slot] != 0u && asciiGids[slot] == gid) hits++;
                    }
                }
                return true;
            }
            if (format == 2)
            {
                if (!ReadU16(table, covOff + 2, out ushort rangeCount)) return false;
                int start = covOff + 4;
                if ((long)start + rangeCount * 6L > table.Length) return false;
                for (int i = 0; i < rangeCount; i++)
                {
                    int rec = start + i * 6;
                    ushort lo = BinaryPrimitives.ReadUInt16BigEndian(table.Slice(rec, 2));
                    ushort hi = BinaryPrimitives.ReadUInt16BigEndian(table.Slice(rec + 2, 2));
                    for (int slot = 0; slot < AsciiCount; slot++)
                    {
                        uint g = asciiGids[slot];
                        if (g != 0u && g >= lo && g <= hi) hits++;
                    }
                }
                return true;
            }
            return false;
        }

        private static bool MarkGsubLigatureAsciiOnly(ReadOnlySpan<byte> table, int stOff, uint[] asciiGids, bool[] complex)
        {
            if (!ReadU16(table, stOff, out ushort fmt) || fmt != 1 ||
                !ReadU16(table, stOff + 2, out ushort covRel) ||
                !ReadU16(table, stOff + 4, out ushort setCount))
                return false;

            int covOff = stOff + covRel;
            if (!ReadU16(table, covOff, out ushort covFmt) || !ReadU16(table, covOff + 2, out ushort covCnt))
                return false;

            static bool CheckSet(
                ReadOnlySpan<byte> table,
                int stOff,
                ushort setCount,
                ushort firstGid,
                ushort covIdx,
                uint[] asciiGids,
                bool[] complex)
            {
                if (!IsAsciiGlyph(firstGid, asciiGids)) return true;
                if (covIdx >= setCount) return false;
                if (!ReadU16(table, stOff + 6 + covIdx * 2, out ushort setRel)) return false;
                int setOff = stOff + setRel;
                if (!ReadU16(table, setOff, out ushort ligCount)) return false;
                for (int k = 0; k < ligCount; k++)
                {
                    if (!ReadU16(table, setOff + 2 + k * 2, out ushort ligRel)) return false;
                    int ligOff = setOff + ligRel;
                    if (!ReadU16(table, ligOff + 2, out ushort compCount)) return false;
                    bool allAscii = compCount >= 2;
                    for (int c = 0; allAscii && c + 1 < compCount; c++)
                    {
                        if (!ReadU16(table, ligOff + 4 + c * 2, out ushort cgid)) return false;
                        if (!IsAsciiGlyph(cgid, asciiGids)) allAscii = false;
                    }
                    if (allAscii)
                    {
                        for (int slot = 0; slot < AsciiCount; slot++)
                        {
                            if (asciiGids[slot] == firstGid) complex[slot] = true;
                        }
                        break;
                    }
                }
                return true;
            }

            if (covFmt == 1)
            {
                for (ushort i = 0; i < covCnt; i++)
                {
                    if (!ReadU16(table, covOff + 4 + i * 2, out ushort gid)) return false;
                    if (!CheckSet(table, stOff, setCount, gid, i, asciiGids, complex)) return false;
                }
                return true;
            }
            if (covFmt == 2)
            {
                for (int i = 0; i < covCnt; i++)
                {
                    int rec = covOff + 4 + i * 6;
                    if (!ReadU16(table, rec, out ushort lo) ||
                        !ReadU16(table, rec + 2, out ushort hi) ||
                        !ReadU16(table, rec + 4, out ushort startCov))
                        return false;
                    for (uint g = lo; g <= hi; g++)
                    {
                        ushort cidx = (ushort)(startCov + (g - lo));
                        if (!CheckSet(table, stOff, setCount, (ushort)g, cidx, asciiGids, complex)) return false;
                    }
                }
                return true;
            }
            return false;
        }

        private static bool MarkContextFormat3(
            ReadOnlySpan<byte> table,
            int stOff,
            bool isChaining,
            uint[] asciiGids,
            bool[] complex)
        {
            // Every coverage in backtrack/input/lookahead must match for the rule to fire;
            // marking only the single coverage with the fewest ASCII hits is 100% sound.
            int bestOff = 0;
            int bestTier = 99;
            int bestHits = int.MaxValue;

            static bool Consider(
                ReadOnlySpan<byte> table,
                int stOff,
                ushort rel,
                bool isInput,
                uint[] asciiGids,
                ref int bestOff,
                ref int bestTier,
                ref int bestHits)
            {
                if (!CountCoverageAsciiHits(table, stOff + rel, asciiGids, out int hits)) return false;
                int tier = hits == 0 ? 0 : (isInput ? 1 : 2);
                if (tier < bestTier || (tier == bestTier && hits < bestHits))
                {
                    bestTier = tier;
                    bestHits = hits;
                    bestOff = stOff + rel;
                }
                return true;
            }

            if (isChaining)
            {
                if (!ReadU16(table, stOff + 2, out ushort bc)) return false;
                int icOff = stOff + 4 + bc * 2;
                if (!ReadU16(table, icOff, out ushort ic) || ic == 0) return false;
                for (int i = 0; i < ic; i++)
                {
                    if (!ReadU16(table, icOff + 2 + i * 2, out ushort rel) ||
                        !Consider(table, stOff, rel, true, asciiGids, ref bestOff, ref bestTier, ref bestHits))
                        return false;
                }
                for (int i = 0; i < bc; i++)
                {
                    if (!ReadU16(table, stOff + 4 + i * 2, out ushort rel) ||
                        !Consider(table, stOff, rel, false, asciiGids, ref bestOff, ref bestTier, ref bestHits))
                        return false;
                }
                int lcOff = icOff + 2 + ic * 2;
                if (!ReadU16(table, lcOff, out ushort lc)) return false;
                for (int i = 0; i < lc; i++)
                {
                    if (!ReadU16(table, lcOff + 2 + i * 2, out ushort rel) ||
                        !Consider(table, stOff, rel, false, asciiGids, ref bestOff, ref bestTier, ref bestHits))
                        return false;
                }
            }
            else
            {
                if (!ReadU16(table, stOff + 2, out ushort gc) || gc == 0) return false;
                for (int i = 0; i < gc; i++)
                {
                    if (!ReadU16(table, stOff + 6 + i * 2, out ushort rel) ||
                        !Consider(table, stOff, rel, true, asciiGids, ref bestOff, ref bestTier, ref bestHits))
                        return false;
                }
            }

            if (bestHits == 0) return true;
            return MarkCoverage(table, bestOff, asciiGids, complex);
        }

        private static bool MarkChainingContextFormat2(
            ReadOnlySpan<byte> table,
            int stOff,
            uint[] asciiGids,
            bool[] complex)
        {
            // If every rule requires a non-zero lookahead class, mark only lookahead glyphs in those classes.
            if (ReadU16(table, stOff + 8, out ushort lcdRel) &&
                ReadU16(table, stOff + 10, out ushort setCount) &&
                lcdRel != 0)
            {
                Span<ushort> laClasses = stackalloc ushort[64];
                int laCount = 0;
                bool ok = true;
                bool anyRule = false;
                for (int i = 0; ok && i < setCount; i++)
                {
                    if (!ReadU16(table, stOff + 12 + i * 2, out ushort setRel)) { ok = false; break; }
                    if (setRel == 0) continue;
                    int csetOff = stOff + setRel;
                    if (!ReadU16(table, csetOff, out ushort rcnt)) { ok = false; break; }
                    for (int r = 0; ok && r < rcnt; r++)
                    {
                        if (!ReadU16(table, csetOff + 2 + r * 2, out ushort rrel)) { ok = false; break; }
                        int ro = csetOff + rrel;
                        if (!ReadU16(table, ro, out ushort bc) ||
                            !ReadU16(table, ro + 2 + bc * 2, out ushort ic) || ic == 0 ||
                            !ReadU16(table, ro + 4 + (bc + ic - 1) * 2, out ushort lc))
                        {
                            ok = false; break;
                        }
                        anyRule = true;
                        if (lc == 0 ||
                            !ReadU16(table, ro + 6 + (bc + ic - 1) * 2, out ushort firstLa) ||
                            firstLa == 0)
                        {
                            ok = false; break;
                        }
                        bool seen = false;
                        for (int k = 0; k < laCount; k++)
                        {
                            if (laClasses[k] == firstLa) { seen = true; break; }
                        }
                        if (!seen)
                        {
                            if (laCount >= laClasses.Length) { ok = false; break; }
                            laClasses[laCount++] = firstLa;
                        }
                    }
                }
                if (ok && anyRule && laCount != 0)
                {
                    int lco = stOff + lcdRel;
                    if (ReadU16(table, lco, out ushort lfmt))
                    {
                        static bool ClassUsed(ReadOnlySpan<ushort> classes, int count, ushort c)
                        {
                            for (int k = 0; k < count; k++)
                            {
                                if (classes[k] == c) return true;
                            }
                            return false;
                        }

                        if (lfmt == 1 &&
                            ReadU16(table, lco + 2, out ushort startGid) &&
                            ReadU16(table, lco + 4, out ushort gcnt))
                        {
                            for (int idx = 0; idx < gcnt; idx++)
                            {
                                if (!ReadU16(table, lco + 6 + idx * 2, out ushort cls)) return false;
                                if (ClassUsed(laClasses, laCount, cls))
                                {
                                    uint gid = (uint)startGid + (uint)idx;
                                    for (int slot = 0; slot < AsciiCount; slot++)
                                    {
                                        if (asciiGids[slot] == gid) complex[slot] = true;
                                    }
                                }
                            }
                            return true;
                        }
                        if (lfmt == 2 && ReadU16(table, lco + 2, out ushort rcnt))
                        {
                            for (int idx = 0; idx < rcnt; idx++)
                            {
                                int rec = lco + 4 + idx * 6;
                                if (!ReadU16(table, rec, out ushort lo) ||
                                    !ReadU16(table, rec + 2, out ushort hi) ||
                                    !ReadU16(table, rec + 4, out ushort cls))
                                    return false;
                                if (ClassUsed(laClasses, laCount, cls))
                                {
                                    for (int slot = 0; slot < AsciiCount; slot++)
                                    {
                                        uint g = asciiGids[slot];
                                        if (g >= lo && g <= hi) complex[slot] = true;
                                    }
                                }
                            }
                            return true;
                        }
                    }
                }
            }

            if (!ReadU16(table, stOff + 2, out ushort covRel)) return false;
            return MarkCoverage(table, stOff + covRel, asciiGids, complex);
        }

        private static bool MarkCoverage(ReadOnlySpan<byte> table, int covOff, uint[] asciiGids, bool[] complex)
        {
            if (!ReadU16(table, covOff, out ushort format)) return false;
            if (format == 1)
            {
                if (!ReadU16(table, covOff + 2, out ushort glyphCount)) return false;
                int start = covOff + 4;
                if ((long)start + glyphCount * 2L > table.Length) return false;
                for (int i = 0; i < glyphCount; i++)
                {
                    ushort gid = BinaryPrimitives.ReadUInt16BigEndian(table.Slice(start + i * 2, 2));
                    for (int slot = 0; slot < AsciiCount; slot++)
                    {
                        if (asciiGids[slot] == gid) complex[slot] = true;
                    }
                }
                return true;
            }
            if (format == 2)
            {
                if (!ReadU16(table, covOff + 2, out ushort rangeCount)) return false;
                int start = covOff + 4;
                if ((long)start + rangeCount * 6L > table.Length) return false;
                for (int i = 0; i < rangeCount; i++)
                {
                    int rec = start + i * 6;
                    ushort lo = BinaryPrimitives.ReadUInt16BigEndian(table.Slice(rec, 2));
                    ushort hi = BinaryPrimitives.ReadUInt16BigEndian(table.Slice(rec + 2, 2));
                    for (int slot = 0; slot < AsciiCount; slot++)
                    {
                        uint g = asciiGids[slot];
                        if (g >= lo && g <= hi) complex[slot] = true;
                    }
                }
                return true;
            }
            return false;
        }

        private static bool CollectActiveLookups(
            ReadOnlySpan<byte> table,
            uint[] defaultTags,
            int lookupCount,
            bool[] activeLookups)
        {
            if (!ReadU16(table, 4, out ushort scriptListOff) ||
                !ReadU16(table, 6, out ushort featureListOff) ||
                !ReadU16(table, scriptListOff, out ushort scriptCount) ||
                !ReadU16(table, featureListOff, out ushort featureCount))
            {
                return false;
            }

            bool[] activeFeatures = new bool[featureCount];
            uint dfltTag = Tag("DFLT");
            uint latnTag = Tag("latn");
            for (int s = 0; s < scriptCount; s++)
            {
                int rec = scriptListOff + 2 + s * 6;
                if (!ReadU32(table, rec, out uint sTag) || !ReadU16(table, rec + 4, out ushort sRel))
                    return false;
                if (sTag != dfltTag && sTag != latnTag) continue;
                int scriptOff = scriptListOff + sRel;
                if (!ReadU16(table, scriptOff, out ushort defLangRel)) return false;
                if (defLangRel == 0) continue;
                int langOff = scriptOff + defLangRel;
                if (!ReadU16(table, langOff + 2, out ushort reqFeature) ||
                    !ReadU16(table, langOff + 4, out ushort featIdxCount))
                    return false;
                if (reqFeature != 0xFFFF && reqFeature < featureCount)
                    activeFeatures[reqFeature] = true;
                for (int f = 0; f < featIdxCount; f++)
                {
                    if (!ReadU16(table, langOff + 6 + f * 2, out ushort fIdx)) return false;
                    if (fIdx < featureCount) activeFeatures[fIdx] = true;
                }
            }

            for (int f = 0; f < featureCount; f++)
            {
                if (!activeFeatures[f]) continue;
                int rec = featureListOff + 2 + f * 6;
                if (!ReadU32(table, rec, out uint fTag) || !ReadU16(table, rec + 4, out ushort fRel))
                    return false;
                if (Array.IndexOf(defaultTags, fTag) < 0) continue;
                int featOff = featureListOff + fRel;
                if (!ReadU16(table, featOff + 2, out ushort lCount)) return false;
                for (int li = 0; li < lCount; li++)
                {
                    if (!ReadU16(table, featOff + 4 + li * 2, out ushort lIdx)) return false;
                    if (lIdx < lookupCount) activeLookups[lIdx] = true;
                }
            }

            return true;
        }

        private static bool InspectGsub(ReadOnlySpan<byte> gsub, uint[] asciiGids, bool[] complex)
        {
            if (!ReadU16(gsub, 8, out ushort lookupListOff) ||
                !ReadU16(gsub, lookupListOff, out ushort lookupCount))
                return false;

            bool[] active = new bool[lookupCount];
            if (!CollectActiveLookups(gsub, DefaultGsubTags, lookupCount, active))
                return false;

            for (int l = 0; l < lookupCount; l++)
            {
                if (!active[l]) continue;
                if (!ReadU16(gsub, lookupListOff + 2 + l * 2, out ushort lRel)) return false;
                int lOff = lookupListOff + lRel;
                if (!ReadU16(gsub, lOff, out ushort lType) || !ReadU16(gsub, lOff + 4, out ushort stCount))
                    return false;

                for (int st = 0; st < stCount; st++)
                {
                    if (!ReadU16(gsub, lOff + 6 + st * 2, out ushort stRel)) return false;
                    int stOff = lOff + stRel;
                    ushort effType = lType;
                    if (effType == 7)
                    {
                        if (!ReadU16(gsub, stOff, out ushort extFmt) || extFmt != 1 ||
                            !ReadU16(gsub, stOff + 2, out effType) ||
                            !ReadU32(gsub, stOff + 4, out uint extRel) ||
                            extRel > int.MaxValue)
                            return false;
                        stOff += (int)extRel;
                    }

                    if (effType == 4)
                    {
                        if (!MarkGsubLigatureAsciiOnly(gsub, stOff, asciiGids, complex)) return false;
                    }
                    else if (effType is 1 or 2 or 3 or 8)
                    {
                        if (!ReadU16(gsub, stOff + 2, out ushort covRel)) return false;
                        if (!MarkCoverage(gsub, stOff + covRel, asciiGids, complex)) return false;
                    }
                    else if (effType is 5 or 6)
                    {
                        if (!ReadU16(gsub, stOff, out ushort fmt)) return false;
                        if (effType == 6 && fmt == 2)
                        {
                            if (!MarkChainingContextFormat2(gsub, stOff, asciiGids, complex)) return false;
                        }
                        else if (fmt is 1 or 2)
                        {
                            if (!ReadU16(gsub, stOff + 2, out ushort covRel)) return false;
                            if (!MarkCoverage(gsub, stOff + covRel, asciiGids, complex)) return false;
                        }
                        else if (fmt == 3)
                        {
                            if (!MarkContextFormat3(gsub, stOff, isChaining: effType == 6, asciiGids, complex))
                                return false;
                        }
                        else
                        {
                            Array.Fill(complex, true);
                        }
                    }
                    else
                    {
                        Array.Fill(complex, true);
                    }
                }
            }

            return true;
        }

        private static bool InspectGpos(ReadOnlySpan<byte> gpos, uint[] asciiGids, bool[] complex, ref bool hasPairPos)
        {
            if (!ReadU16(gpos, 8, out ushort lookupListOff) ||
                !ReadU16(gpos, lookupListOff, out ushort lookupCount))
                return false;

            bool[] active = new bool[lookupCount];
            if (!CollectActiveLookups(gpos, DefaultGposTags, lookupCount, active))
                return false;

            for (int l = 0; l < lookupCount; l++)
            {
                if (!active[l]) continue;
                if (!ReadU16(gpos, lookupListOff + 2 + l * 2, out ushort lRel)) return false;
                int lOff = lookupListOff + lRel;
                if (!ReadU16(gpos, lOff, out ushort lType) || !ReadU16(gpos, lOff + 4, out ushort stCount))
                    return false;

                for (int st = 0; st < stCount; st++)
                {
                    if (!ReadU16(gpos, lOff + 6 + st * 2, out ushort stRel)) return false;
                    int stOff = lOff + stRel;
                    ushort effType = lType;
                    if (effType == 9)
                    {
                        if (!ReadU16(gpos, stOff, out ushort extFmt) || extFmt != 1 ||
                            !ReadU16(gpos, stOff + 2, out effType) ||
                            !ReadU32(gpos, stOff + 4, out uint extRel) ||
                            extRel > int.MaxValue)
                            return false;
                        stOff += (int)extRel;
                    }

                    if (effType == 2)
                    {
                        hasPairPos = true;
                        if (!ReadU16(gpos, stOff + 4, out ushort vf1) ||
                            !ReadU16(gpos, stOff + 6, out ushort vf2))
                            return false;
                        // Anything other than XAdvance-only on glyph 1 (or any value on glyph 2) marks covered glyphs complex.
                        if ((vf1 & ~0x0004u) != 0 || vf2 != 0)
                        {
                            if (!ReadU16(gpos, stOff + 2, out ushort covRel)) return false;
                            if (!MarkCoverage(gpos, stOff + covRel, asciiGids, complex)) return false;
                        }
                    }
                    else if (effType == 1)
                    {
                        // Single-glyph positioning is captured by single-char probes; no cross-glyph dependency.
                    }
                    else if (effType is 3 or 4 or 5 or 6)
                    {
                        if (!ReadU16(gpos, stOff + 2, out ushort covRel)) return false;
                        if (!MarkCoverage(gpos, stOff + covRel, asciiGids, complex)) return false;
                    }
                    else
                    {
                        // Contextual / chained contextual GPOS.
                        if (!ReadU16(gpos, stOff, out ushort fmt)) return false;
                        if (effType == 8 && fmt == 2)
                        {
                            if (!MarkChainingContextFormat2(gpos, stOff, asciiGids, complex)) return false;
                        }
                        else if (fmt is 1 or 2)
                        {
                            if (!ReadU16(gpos, stOff + 2, out ushort covRel)) return false;
                            if (!MarkCoverage(gpos, stOff + covRel, asciiGids, complex)) return false;
                        }
                        else if ((effType is 7 or 8) && fmt == 3)
                        {
                            if (!MarkContextFormat3(gpos, stOff, isChaining: effType == 8, asciiGids, complex))
                                return false;
                        }
                        else
                        {
                            Array.Fill(complex, true);
                        }
                    }
                }
            }

            return true;
        }
    }
}

namespace ProGPU.RichText;

/// <summary>Framework-neutral paragraph, list, tab, and table-row formatting state.</summary>
public sealed class RichTextParagraphFormat
{
    public RichTextParagraphAlignment Alignment = RichTextParagraphAlignment.Undefined;
    public float FirstLineIndent;
    public RichTextFormatEffect KeepTogether;
    public RichTextFormatEffect KeepWithNext;
    public float LeftIndent;
    public float LineSpacing;
    public RichTextLineSpacingRule LineSpacingRule = RichTextLineSpacingRule.Single;
    public RichTextMarkerAlignment ListAlignment = RichTextMarkerAlignment.Left;
    public int ListLevelIndex;
    public int ListStart = 1;
    public RichTextMarkerStyle ListStyle = RichTextMarkerStyle.Period;
    public float ListTab;
    public RichTextMarkerType ListType;
    public RichTextFormatEffect NoLineNumber;
    public RichTextFormatEffect PageBreakBefore;
    public float RightIndent;
    public RichTextFormatEffect RightToLeft = RichTextFormatEffect.Undefined;
    public float SpaceAfter;
    public float SpaceBefore;
    public RichTextParagraphStyle Style = RichTextParagraphStyle.Normal;
    public RichTextFormatEffect WidowControl = RichTextFormatEffect.On;
    public readonly List<RichTextTab> Tabs = new();
    public float DefaultTabStop = 36f;
    public bool IsTableRow;
    public float[]? TableCellRightEdges;
    public float TableCellPadding = 8f;
    public float TableBorderThickness = 1f;
    public RichTextColor? TableBorderColor;
    public RichTextColor?[]? TableCellBackgrounds;
    public int[]? TableCellColumnSpans;
    public byte[]? TableCellVerticalMergeFlags;

    public RichTextParagraphFormat Clone()
    {
        var clone = new RichTextParagraphFormat
        {
            Alignment = Alignment,
            FirstLineIndent = FirstLineIndent,
            KeepTogether = KeepTogether,
            KeepWithNext = KeepWithNext,
            LeftIndent = LeftIndent,
            LineSpacing = LineSpacing,
            LineSpacingRule = LineSpacingRule,
            ListAlignment = ListAlignment,
            ListLevelIndex = ListLevelIndex,
            ListStart = ListStart,
            ListStyle = ListStyle,
            ListTab = ListTab,
            ListType = ListType,
            NoLineNumber = NoLineNumber,
            PageBreakBefore = PageBreakBefore,
            RightIndent = RightIndent,
            RightToLeft = RightToLeft,
            SpaceAfter = SpaceAfter,
            SpaceBefore = SpaceBefore,
            Style = Style,
            WidowControl = WidowControl,
            DefaultTabStop = DefaultTabStop,
            IsTableRow = IsTableRow,
            TableCellRightEdges = TableCellRightEdges is null ? null : (float[])TableCellRightEdges.Clone(),
            TableCellPadding = TableCellPadding,
            TableBorderThickness = TableBorderThickness,
            TableBorderColor = TableBorderColor,
            TableCellBackgrounds = TableCellBackgrounds is null
                ? null
                : (RichTextColor?[])TableCellBackgrounds.Clone(),
            TableCellColumnSpans = TableCellColumnSpans is null
                ? null
                : (int[])TableCellColumnSpans.Clone(),
            TableCellVerticalMergeFlags = TableCellVerticalMergeFlags is null
                ? null
                : (byte[])TableCellVerticalMergeFlags.Clone()
        };
        clone.Tabs.AddRange(Tabs);
        return clone;
    }

    public void CopyFrom(RichTextParagraphFormat source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Alignment = source.Alignment;
        FirstLineIndent = source.FirstLineIndent;
        KeepTogether = source.KeepTogether;
        KeepWithNext = source.KeepWithNext;
        LeftIndent = source.LeftIndent;
        LineSpacing = source.LineSpacing;
        LineSpacingRule = source.LineSpacingRule;
        ListAlignment = source.ListAlignment;
        ListLevelIndex = source.ListLevelIndex;
        ListStart = source.ListStart;
        ListStyle = source.ListStyle;
        ListTab = source.ListTab;
        ListType = source.ListType;
        NoLineNumber = source.NoLineNumber;
        PageBreakBefore = source.PageBreakBefore;
        RightIndent = source.RightIndent;
        RightToLeft = source.RightToLeft;
        SpaceAfter = source.SpaceAfter;
        SpaceBefore = source.SpaceBefore;
        Style = source.Style;
        WidowControl = source.WidowControl;
        DefaultTabStop = source.DefaultTabStop;
        IsTableRow = source.IsTableRow;
        TableCellRightEdges = source.TableCellRightEdges is null
            ? null
            : (float[])source.TableCellRightEdges.Clone();
        TableCellPadding = source.TableCellPadding;
        TableBorderThickness = source.TableBorderThickness;
        TableBorderColor = source.TableBorderColor;
        TableCellBackgrounds = source.TableCellBackgrounds is null
            ? null
            : (RichTextColor?[])source.TableCellBackgrounds.Clone();
        TableCellColumnSpans = source.TableCellColumnSpans is null
            ? null
            : (int[])source.TableCellColumnSpans.Clone();
        TableCellVerticalMergeFlags = source.TableCellVerticalMergeFlags is null
            ? null
            : (byte[])source.TableCellVerticalMergeFlags.Clone();
        Tabs.Clear();
        Tabs.AddRange(source.Tabs);
    }
}

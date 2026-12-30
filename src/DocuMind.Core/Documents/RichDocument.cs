using System.Text;

namespace DocuMind.Core.Documents;

/// <summary>
/// Format-neutral document used for display, editing, PDF layout and text extraction.
/// All lengths are in points. <c>SourceId</c> links an element to its original in a DOCX file, which lets
/// <see cref="DocxWriter"/> touch only what really changed.
/// </summary>
public sealed class RichDocument
{
    public PageSetup Page { get; set; } = new();
    public List<Block> Blocks { get; } = [];
    public List<Block> Header { get; } = [];
    public List<Block> Footer { get; } = [];

    /// <summary>Things that could not be represented; shown to the user when the document opens.</summary>
    public HashSet<string> Limitations { get; } = [];

    public string ToPlainText()
    {
        var sb = new StringBuilder();
        AppendText(sb, Blocks);
        return sb.ToString().Trim('\n');
    }

    private static void AppendText(StringBuilder sb, IEnumerable<Block> blocks)
    {
        foreach (var b in blocks)
        {
            if (b is ParagraphBlock p)
            {
                if (p.ListLabel is { } label) sb.Append(' ', p.ListLevel * 2).Append(label is "•" or "◦" or "▪" ? "- " : label + " ");
                sb.Append(p.PlainText).Append('\n');
            }
            else if (b is TableBlock t)
            {
                foreach (var row in t.Rows)
                {
                    var cells = row.Cells.Where(c => !c.ContinuesAbove).Select(c =>
                    {
                        var inner = new StringBuilder();
                        AppendText(inner, c.Blocks);
                        return inner.ToString().Trim().ReplaceLineEndings(" ");
                    });
                    sb.Append(string.Join('\t', cells)).Append('\n');
                }
                sb.Append('\n');
            }
        }
    }
}

public sealed record PageSetup
{
    public double Width { get; init; } = 595.3;
    public double Height { get; init; } = 841.9;
    public double Left { get; init; } = 70.9;
    public double Right { get; init; } = 70.9;
    public double Top { get; init; } = 70.9;
    public double Bottom { get; init; } = 70.9;
    public double HeaderDistance { get; init; } = 35.4;
    public double FooterDistance { get; init; } = 35.4;
    public double ContentWidth => Math.Max(72, Width - Left - Right);
}

public enum TextAlign { Left, Center, Right, Justify }
public enum ListKind { None, Bullet, Number }

public abstract class Block
{
    public string? SourceId { get; set; }
}

public sealed record TabStop(double Position, TextAlign Align, bool Dots);

public sealed class ParagraphBlock : Block
{
    public List<Inline> Inlines { get; } = [];
    public TextAlign Align { get; set; }
    /// <summary>0 for body text, 1–6 for headings.</summary>
    public int Heading { get; set; }
    public double SpaceBefore { get; set; }
    public double SpaceAfter { get; set; }
    /// <summary>Multiplier of the font's natural line height.</summary>
    public double LineSpacing { get; set; } = 1;
    public double IndentLeft { get; set; }
    public double IndentRight { get; set; }
    /// <summary>Negative for a hanging indent.</summary>
    public double FirstLine { get; set; }
    public ListKind List { get; set; }
    public int ListLevel { get; set; }
    public string? ListLabel { get; set; }
    public int ListNumber { get; set; } = 1;
    public string? ListId { get; set; }
    public bool PageBreakBefore { get; set; }
    public bool KeepWithNext { get; set; }
    public string? Shading { get; set; }
    public bool RuleBelow { get; set; }
    public List<TabStop> Tabs { get; } = [];

    public string PlainText => string.Concat(Inlines.Select(i => i switch
    {
        TextRun t => t.Text,
        ObjectRun o => o.Label,
        _ => ""
    }));

    public static ParagraphBlock Of(string text, double size = 11, bool bold = false, string? font = null)
    {
        var p = new ParagraphBlock();
        p.Inlines.Add(new TextRun(text) { Size = size, Bold = bold, Font = font ?? "Calibri" });
        return p;
    }
}

public sealed class TableBlock : Block
{
    public List<TableRow> Rows { get; } = [];
    public List<double> ColumnWidths { get; } = [];
    public bool Borders { get; set; } = true;
    public string BorderColor { get; set; } = "#9AA0A6";
}

public sealed class TableRow
{
    public List<TableCell> Cells { get; } = [];
    public bool IsHeader { get; set; }
    public double MinHeight { get; set; }
}

public sealed class TableCell
{
    public List<Block> Blocks { get; } = [];
    public int ColumnSpan { get; set; } = 1;
    /// <summary>The cell continues a vertical merge started above.</summary>
    public bool ContinuesAbove { get; set; }
    public string? Fill { get; set; }
}

public abstract record Inline
{
    public string? SourceId { get; init; }
}

/// <summary>Text; may contain '\n' (line break) and '\t'.</summary>
public sealed record TextRun(string Text) : Inline
{
    public string Font { get; init; } = "Calibri";
    public double Size { get; init; } = 11;
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Strike { get; init; }
    public string? Color { get; init; }
    public string? Highlight { get; init; }
    public bool Superscript { get; init; }
    public bool Subscript { get; init; }
    public string? Link { get; init; }
    /// <summary>PAGE or NUMPAGES when the text is a live field in a header or footer.</summary>
    public string? Field { get; init; }

    public bool SameFormat(TextRun o) => this with { Text = "", SourceId = null } == o with { Text = "", SourceId = null };
}

public sealed record ImageRun(byte[] Data, double Width, double Height) : Inline;

/// <summary>Something DocuMind keeps but cannot draw or edit (chart, equation, embedded object).</summary>
public sealed record ObjectRun(string Label) : Inline;

public sealed record PageBreakRun : Inline;

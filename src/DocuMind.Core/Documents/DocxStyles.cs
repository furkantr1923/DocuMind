using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DocuMind.Core.Documents;

internal sealed record ParaFormat
{
    public TextAlign Align { get; init; }
    public int Heading { get; init; }
    public double SpaceBefore { get; init; }
    public double SpaceAfter { get; init; }
    public double LineSpacing { get; init; } = 1;
    public double IndentLeft { get; init; }
    public double IndentRight { get; init; }
    public double FirstLine { get; init; }
    public bool HasOwnIndent { get; init; }
    public int? NumId { get; init; }
    public int NumLevel { get; init; }
    public bool PageBreakBefore { get; init; }
    public bool KeepWithNext { get; init; }
    public string? Shading { get; init; }
    public bool RuleBelow { get; init; }
    public IReadOnlyList<TabStop> Tabs { get; init; } = [];
}

internal sealed record ListLevelInfo(string Format, string Pattern, int Start, double IndentLeft, double FirstLine)
{
    public bool IsBullet => Format == "bullet";
    public bool IsNone => Format == "none";
}

/// <summary>Resolves the DOCX style cascade: document defaults → style chain → direct formatting.</summary>
internal sealed class DocxStyles
{
    private readonly Dictionary<string, Style> _styles = [];
    private readonly string? _defaultParagraph;
    private readonly RunPropertiesBaseStyle? _runDefaults;
    private readonly ParagraphPropertiesBaseStyle? _paraDefaults;
    private readonly Dictionary<int, (int Abstract, Dictionary<int, Level> Overrides)> _nums = [];
    private readonly Dictionary<int, AbstractNum> _abstracts = [];
    private readonly string _minor, _major;

    public DocxStyles(MainDocumentPart main)
    {
        var styles = main.StyleDefinitionsPart?.Styles;
        foreach (var s in styles?.Elements<Style>() ?? [])
            if (s.StyleId?.Value is { } id) _styles.TryAdd(id, s);
        _defaultParagraph = _styles.Values.FirstOrDefault(s => s.Type?.InnerText == "paragraph" && s.Default?.Value == true)?.StyleId?.Value;
        _runDefaults = styles?.DocDefaults?.RunPropertiesDefault?.RunPropertiesBaseStyle;
        _paraDefaults = styles?.DocDefaults?.ParagraphPropertiesDefault?.ParagraphPropertiesBaseStyle;

        var fonts = main.ThemePart?.Theme?.ThemeElements?.FontScheme;
        _minor = fonts?.MinorFont?.LatinFont?.Typeface?.Value is { Length: > 0 } mi ? mi : "Calibri";
        _major = fonts?.MajorFont?.LatinFont?.Typeface?.Value is { Length: > 0 } ma ? ma : "Calibri";

        var numbering = main.NumberingDefinitionsPart?.Numbering;
        foreach (var a in numbering?.Elements<AbstractNum>() ?? [])
            if (a.AbstractNumberId?.Value is { } id) _abstracts.TryAdd(id, a);
        foreach (var n in numbering?.Elements<NumberingInstance>() ?? [])
            if (n.NumberID?.Value is { } id && n.AbstractNumId?.Val?.Value is { } aid)
                _nums.TryAdd(id, (aid, n.Elements<LevelOverride>().Where(o => o.Level is not null && o.LevelIndex is not null)
                    .ToDictionary(o => o.LevelIndex!.Value, o => o.Level!)));
    }

    // ---- lookups used by the writer ----
    public string? StyleIdForHeading(int level) => _styles.Values
        .FirstOrDefault(s => s.Type?.InnerText == "paragraph" && HeadingOf(s) == level)?.StyleId?.Value;

    public string? DefaultParagraphStyle => _defaultParagraph;

    private static int HeadingOf(Style s)
    {
        var name = s.StyleName?.Val?.Value?.ToLowerInvariant() ?? "";
        if (name.StartsWith("heading ") && int.TryParse(name[8..], out var n) && n is >= 1 and <= 6) return n;
        return s.StyleParagraphProperties?.OutlineLevel?.Val?.Value is { } o and >= 0 and < 6 ? o + 1 : 0;
    }

    private List<Style> Chain(string? id)
    {
        var chain = new List<Style>();
        while (id is not null && _styles.TryGetValue(id, out var s) && !chain.Contains(s) && chain.Count < 20)
        {
            chain.Insert(0, s);
            id = s.BasedOn?.Val?.Value;
        }
        return chain;
    }

    // ---- paragraphs ----
    public ParaFormat Resolve(Paragraph p)
    {
        var ppr = p.ParagraphProperties;
        var chain = Chain(ppr?.ParagraphStyleId?.Val?.Value ?? _defaultParagraph);
        var f = new ParaFormat();
        f = Apply(f, _paraDefaults, false);
        foreach (var s in chain)
        {
            f = Apply(f, s.StyleParagraphProperties, false);
            if (HeadingOf(s) is > 0 and var h) f = f with { Heading = h };
        }
        return Apply(f, ppr, true);
    }

    private static ParaFormat Apply(ParaFormat f, OpenXmlElement? p, bool direct)
    {
        if (p is null) return f;
        foreach (var e in p.ChildElements)
        {
            switch (e)
            {
                // Enum values are compared as text: other programs sometimes write values the SDK refuses to parse.
                case Justification { Val.InnerText: var j }:
                    f = f with { Align = j switch { "center" => TextAlign.Center, "right" or "end" => TextAlign.Right, "both" or "distribute" => TextAlign.Justify, _ => TextAlign.Left } };
                    break;
                case SpacingBetweenLines s:
                    if (Twips(s.Before?.Value) is { } sb) f = f with { SpaceBefore = sb };
                    if (Twips(s.After?.Value) is { } sa) f = f with { SpaceAfter = sa };
                    if (double.TryParse(s.Line?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var line))
                        f = f with { LineSpacing = s.LineRule?.InnerText is "exact" or "atLeast" ? Math.Max(1, line / 20 / 13.5) : line / 240 };
                    break;
                case Indentation i:
                    f = f with
                    {
                        IndentLeft = Twips(i.Left?.Value ?? i.Start?.Value) ?? f.IndentLeft,
                        IndentRight = Twips(i.Right?.Value ?? i.End?.Value) ?? f.IndentRight,
                        FirstLine = Twips(i.Hanging?.Value) is { } hang ? -hang : Twips(i.FirstLine?.Value) ?? f.FirstLine,
                        HasOwnIndent = f.HasOwnIndent || direct && (i.Left ?? i.Start) is not null
                    };
                    break;
                case NumberingProperties n:
                    f = f with { NumId = n.NumberingId?.Val?.Value ?? f.NumId, NumLevel = n.NumberingLevelReference?.Val?.Value ?? f.NumLevel };
                    break;
                case PageBreakBefore b: f = f with { PageBreakBefore = On(b) }; break;
                case KeepNext k: f = f with { KeepWithNext = On(k) }; break;
                case Shading s: f = f with { Shading = Hex(s.Fill?.Value) }; break;
                case ParagraphBorders { BottomBorder.Val.InnerText: var bv }: f = f with { RuleBelow = bv is not ("none" or "nil") }; break;
                case OutlineLevel { Val.Value: var o }: f = f with { Heading = o < 6 ? o + 1 : 0 }; break;
                case Tabs t:
                    f = f with
                    {
                        Tabs = f.Tabs.Concat(t.Elements<DocumentFormat.OpenXml.Wordprocessing.TabStop>()
                            .Where(x => x.Position is not null && x.Val?.InnerText != "clear")
                            .Select(x => new TabStop(x.Position!.Value / 20.0,
                                x.Val?.InnerText switch { "right" or "end" => TextAlign.Right, "center" => TextAlign.Center, _ => TextAlign.Left },
                                x.Leader?.InnerText == "dot"))).OrderBy(x => x.Position).ToList()
                    };
                    break;
            }
        }
        return f;
    }

    // ---- runs ----
    public TextRun Resolve(Paragraph p, RunProperties? direct)
    {
        var f = new TextRun("") { Font = "Times New Roman", Size = 10 };
        f = Apply(f, _runDefaults);
        foreach (var s in Chain(p.ParagraphProperties?.ParagraphStyleId?.Val?.Value ?? _defaultParagraph)) f = Apply(f, s.StyleRunProperties);
        if (direct?.RunStyle?.Val?.Value is { } rs)
            foreach (var s in Chain(rs)) f = Apply(f, s.StyleRunProperties);
        return Apply(f, direct);
    }

    public bool IsHidden(Run r) => r.RunProperties?.Vanish is { } v && On(v);

    private TextRun Apply(TextRun f, OpenXmlElement? p)
    {
        if (p is null) return f;
        foreach (var e in p.ChildElements)
        {
            f = e switch
            {
                Bold b => f with { Bold = On(b) },
                Italic i => f with { Italic = On(i) },
                Strike s => f with { Strike = On(s) },
                Underline { Val.InnerText: var u } => f with { Underline = u != "none" },
                FontSize { Val.Value: { } s } when double.TryParse(s, CultureInfo.InvariantCulture, out var half) => f with { Size = half / 2 },
                Color c => f with { Color = Hex(c.Val?.Value) },
                Highlight { Val: { } h } => f with { Highlight = HighlightHex(h.InnerText) },
                Shading s when Hex(s.Fill?.Value) is { } fill => f with { Highlight = fill },
                VerticalTextAlignment { Val.InnerText: var v } => f with { Superscript = v == "superscript", Subscript = v == "subscript" },
                RunFonts r => f with { Font = FontOf(r) ?? f.Font },
                _ => f
            };
        }
        return f;
    }

    private string? FontOf(RunFonts r)
    {
        if (r.AsciiTheme?.InnerText is { } theme) return theme.StartsWith("major") ? _major : _minor;
        return r.Ascii?.Value ?? r.HighAnsi?.Value;
    }

    // ---- numbering ----
    public int AbstractOf(int num) => _nums.TryGetValue(num, out var n) ? n.Abstract : -num;

    public ListLevelInfo? NumberingLevel(int num, int level)
    {
        if (!_nums.TryGetValue(num, out var n)) return null;
        if (!n.Overrides.TryGetValue(level, out var l))
            l = _abstracts.GetValueOrDefault(n.Abstract)?.Elements<Level>().FirstOrDefault(x => x.LevelIndex?.Value == level);
        if (l is null) return null;
        var ind = l.PreviousParagraphProperties?.Indentation;
        return new ListLevelInfo(l.NumberingFormat?.Val?.InnerText ?? "decimal", l.LevelText?.Val?.Value ?? $"%{level + 1}.",
            l.StartNumberingValue?.Val?.Value ?? 1,
            Twips(ind?.Left?.Value ?? ind?.Start?.Value) ?? 36 * (level + 1),
            Twips(ind?.Hanging?.Value) is { } h ? -h : Twips(ind?.FirstLine?.Value) ?? -18);
    }

    public static string FormatNumber(int n, string format) => format switch
    {
        "lowerLetter" => Letters(n).ToLowerInvariant(),
        "upperLetter" => Letters(n),
        "lowerRoman" => Roman(n).ToLowerInvariant(),
        "upperRoman" => Roman(n),
        "decimalZero" => n.ToString("00", CultureInfo.InvariantCulture),
        _ => n.ToString(CultureInfo.InvariantCulture)
    };

    private static string Letters(int n) => n < 1 ? "" : new string((char)('A' + (n - 1) % 26), (n - 1) / 26 + 1);

    private static string Roman(int n)
    {
        (int, string)[] map = [(1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")];
        var s = "";
        foreach (var (v, r) in map) while (n >= v) { s += r; n -= v; }
        return s;
    }

    public bool HasBorders(Table t)
    {
        var own = t.GetFirstChild<TableProperties>()?.TableBorders;
        if (own is not null) return Visible(own);
        foreach (var s in Enumerable.Reverse(Chain(t.GetFirstChild<TableProperties>()?.TableStyle?.Val?.Value)))
            if (s.StyleTableProperties?.TableBorders is { } b) return Visible(b);
        // Some writers put the lines on every cell instead of the table.
        return t.Descendants<TableCellBorders>().FirstOrDefault() is { } cell && Visible(cell);

        static bool Visible(OpenXmlElement b) => b.Elements<BorderType>().Any(x => x.Val?.InnerText is { } v && v is not ("none" or "nil"));
    }

    private static double? Twips(string? v)
        => double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var t) ? t / 20 : null;

    private static bool On(OnOffType e) => e.Val?.InnerText is not ("0" or "false" or "off");

    public static string? Hex(string? v) => v is { Length: 6 } && v.All(Uri.IsHexDigit) ? "#" + v.ToUpperInvariant() : null;

    private static string? HighlightHex(string? name) => name switch
    {
        "yellow" => "#FFFF00", "green" => "#00FF00", "cyan" => "#00FFFF", "magenta" => "#FF00FF", "blue" => "#0000FF",
        "red" => "#FF0000", "darkBlue" => "#000080", "darkCyan" => "#008080", "darkGreen" => "#008000", "darkMagenta" => "#800080",
        "darkRed" => "#800000", "darkYellow" => "#808000", "darkGray" => "#808080", "lightGray" => "#C0C0C0", "black" => "#000000",
        _ => null
    };
}

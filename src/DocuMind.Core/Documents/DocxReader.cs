using System.Globalization;
using DocuMind.Core.Common;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using WP = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using V = DocumentFormat.OpenXml.Vml;

namespace DocuMind.Core.Documents;

/// <summary>Reads DOCX into a <see cref="RichDocument"/>, resolving styles, numbering, theme fonts and images.</summary>
public sealed class DocxReader
{
    private readonly WordprocessingDocument _word;
    private readonly Dictionary<Paragraph, string> _paragraphIds = new(ReferenceEqualityComparer.Instance as IEqualityComparer<Paragraph>);
    private readonly Dictionary<Table, string> _tableIds = new(ReferenceEqualityComparer.Instance as IEqualityComparer<Table>);
    private readonly Dictionary<(int Num, int Level), int> _counters = [];
    private readonly RichDocument _result = new();
    private int _objectCounter;

    internal DocxStyles Styles { get; }

    /// <summary>Original XML of non-text inlines, by the id given to the model.</summary>
    internal Dictionary<string, OpenXmlElement> Objects { get; } = [];
    internal Dictionary<string, Paragraph> Paragraphs { get; } = [];
    internal Dictionary<string, Table> Tables { get; } = [];

    internal DocxReader(WordprocessingDocument word)
    {
        _word = word;
        Styles = new DocxStyles(word.MainDocumentPart ?? throw new DocuMindException("Word belgesinin içeriği okunamadı."));
    }

    public static RichDocument Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            using var word = WordprocessingDocument.Open(stream, false, new OpenSettings { AutoSave = false });
            return new DocxReader(word).Read();
        }
        catch (Exception e) when (e is OpenXmlPackageException or FileFormatException or InvalidDataException or System.Xml.XmlException)
        {
            throw Unreadable(stream, "Word", e);
        }
    }

    internal static DocuMindException Unreadable(Stream s, string kind, Exception e)
    {
        // Password-protected Office files are OLE containers instead of ZIP packages.
        s.Position = 0;
        Span<byte> sig = stackalloc byte[4];
        var n = s.Read(sig);
        return n == 4 && sig[0] == 0xD0 && sig[1] == 0xCF
            ? new DocuMindException($"Bu {kind} dosyası parola korumalı ya da eski biçimde kaydedilmiş. Parolayı {kind} içinde kaldırıp yeniden deneyin.", e)
            : new DocuMindException($"{kind} dosyası bozuk ya da geçerli değil.", e);
    }

    internal RichDocument Read()
    {
        var main = _word.MainDocumentPart!;
        var body = main.Document?.Body ?? throw new DocuMindException("Word belgesinin içeriği okunamadı.");

        var n = 0;
        foreach (var p in body.Descendants<Paragraph>())
        {
            // Paragraphs inside text boxes belong to an opaque object and are not addressable.
            if (p.Ancestors<TextBoxContent>().Any()) continue;
            var id = "p" + n++;
            _paragraphIds[p] = id;
            Paragraphs[id] = p;
        }
        n = 0;
        foreach (var t in body.Descendants<Table>())
        {
            var id = "t" + n++;
            _tableIds[t] = id;
            Tables[id] = t;
        }

        var section = body.Elements<SectionProperties>().LastOrDefault() ?? body.Descendants<SectionProperties>().LastOrDefault();
        _result.Page = ReadPage(section);
        if (body.Descendants<SectionProperties>().Count() > 1)
            _result.Limitations.Add("Belgede birden çok bölüm var; yerleşik görünüm son bölümün sayfa ayarlarını kullanır.");
        ReadBlocks(body, _result.Blocks, main);
        ReadHeaderFooter(section, main);
        return _result;
    }

    private static PageSetup ReadPage(SectionProperties? s)
    {
        var size = s?.GetFirstChild<PageSize>();
        var m = s?.GetFirstChild<PageMargin>();
        double W(UInt32Value? v, double d) => v?.HasValue == true ? v.Value / 20.0 : d;
        double H(Int32Value? v, double d) => v?.HasValue == true ? Math.Abs(v.Value) / 20.0 : d;
        return new PageSetup
        {
            Width = W(size?.Width, 595.3), Height = W(size?.Height, 841.9),
            Left = W(m?.Left, 70.9), Right = W(m?.Right, 70.9), Top = H(m?.Top, 70.9), Bottom = H(m?.Bottom, 70.9),
            HeaderDistance = W(m?.Header, 35.4), FooterDistance = W(m?.Footer, 35.4)
        };
    }

    private void ReadHeaderFooter(SectionProperties? s, MainDocumentPart main)
    {
        if (s is null) return;
        static bool Default(string? t) => t is null or "default";
        try
        {
            var h = s.Elements<HeaderReference>().FirstOrDefault(r => Default(r.Type?.InnerText));
            if (h?.Id?.Value is { } hid && main.GetPartById(hid) is HeaderPart { Header: { } header } hp) ReadBlocks(header, _result.Header, hp);
            var f = s.Elements<FooterReference>().FirstOrDefault(r => Default(r.Type?.InnerText));
            if (f?.Id?.Value is { } fid && main.GetPartById(fid) is FooterPart { Footer: { } footer } fp) ReadBlocks(footer, _result.Footer, fp);
        }
        catch (ArgumentOutOfRangeException) { } // dangling reference
    }

    private void ReadBlocks(OpenXmlElement parent, List<Block> target, OpenXmlPart part)
    {
        foreach (var e in parent.ChildElements)
        {
            switch (e)
            {
                case Paragraph p: target.Add(ReadParagraph(p, part)); break;
                case Table t: target.Add(ReadTable(t, part)); break;
                case SdtBlock { SdtContentBlock: { } c }: ReadBlocks(c, target, part); break;
                case CustomXmlBlock or InsertedRun: ReadBlocks(e, target, part); break;
                case AltChunk: _result.Limitations.Add("Belgeye gömülü dış içerik gösterilmiyor."); break;
            }
        }
    }

    // ---- paragraphs -----------------------------------------------------------------------------------------------

    private ParagraphBlock ReadParagraph(Paragraph p, OpenXmlPart part)
    {
        var style = Styles.Resolve(p);
        var b = new ParagraphBlock
        {
            SourceId = _paragraphIds.GetValueOrDefault(p),
            Align = style.Align,
            Heading = style.Heading,
            SpaceBefore = style.SpaceBefore,
            SpaceAfter = style.SpaceAfter,
            LineSpacing = style.LineSpacing,
            IndentLeft = style.IndentLeft,
            IndentRight = style.IndentRight,
            FirstLine = style.FirstLine,
            PageBreakBefore = style.PageBreakBefore,
            KeepWithNext = style.KeepWithNext,
            Shading = style.Shading,
            RuleBelow = style.RuleBelow
        };
        b.Tabs.AddRange(style.Tabs);
        ApplyNumbering(b, style);

        var field = new FieldState();
        ReadInlines(p, b.Inlines, p, part, null, field);
        MergeRuns(b.Inlines);

        // Section break inside a paragraph starts a new page unless marked continuous.
        if (p.ParagraphProperties?.SectionProperties is { } sect && sect.GetFirstChild<SectionType>()?.Val?.InnerText != "continuous")
            b.Inlines.Add(new PageBreakRun());
        return b;
    }

    private void ApplyNumbering(ParagraphBlock b, ParaFormat style)
    {
        if (style.NumId is not { } num || num == 0) return;
        var level = Math.Clamp(style.NumLevel, 0, 8);
        if (Styles.NumberingLevel(num, level) is not { } def) return;

        var key = Styles.AbstractOf(num);
        _counters[(key, level)] = _counters.TryGetValue((key, level), out var c) ? c + 1 : def.Start;
        for (var deeper = level + 1; deeper < 9; deeper++) _counters.Remove((key, deeper));

        b.ListLevel = level;
        b.ListId = num.ToString(CultureInfo.InvariantCulture);
        b.ListNumber = _counters[(key, level)];
        if (def.IsBullet)
        {
            b.List = ListKind.Bullet;
            b.ListLabel = (level % 3) switch { 0 => "•", 1 => "◦", _ => "▪" };
        }
        else if (def.IsNone) return;
        else
        {
            b.List = ListKind.Number;
            var label = def.Pattern;
            for (var i = 0; i <= level; i++)
            {
                var d = Styles.NumberingLevel(num, i);
                var value = _counters.TryGetValue((key, i), out var v) ? v : d?.Start ?? 1;
                label = label.Replace($"%{i + 1}", DocxStyles.FormatNumber(value, d?.Format ?? "decimal"));
            }
            b.ListLabel = label;
        }
        if (!style.HasOwnIndent)
        {
            b.IndentLeft = def.IndentLeft;
            b.FirstLine = def.FirstLine;
        }
    }

    private sealed class FieldState
    {
        public int Depth;
        public bool InCode;
        public string Code = "";
    }

    private void ReadInlines(OpenXmlElement parent, List<Inline> target, Paragraph owner, OpenXmlPart part, string? link, FieldState field)
    {
        foreach (var e in parent.ChildElements)
        {
            switch (e)
            {
                case Run r: ReadRun(r, target, owner, part, link, field); break;
                case Hyperlink h:
                    var url = h.Id?.Value is { } id ? part.HyperlinkRelationships.FirstOrDefault(x => x.Id == id)?.Uri?.OriginalString : null;
                    ReadInlines(h, target, owner, part, url ?? link, field);
                    break;
                case SimpleField sf:
                    var before = target.Count;
                    ReadInlines(sf, target, owner, part, link, field);
                    MarkField(target, before, sf.Instruction?.Value ?? "");
                    break;
                case SdtRun { SdtContentRun: { } c }: ReadInlines(c, target, owner, part, link, field); break;
                case InsertedRun or MoveToRun:
                    _result.Limitations.Add("Belgede izlenen değişiklikler var; eklemeler gösterilir, silinenler gizlenir.");
                    ReadInlines(e, target, owner, part, link, field);
                    break;
                case DeletedRun or MoveFromRun: break;
                case DocumentFormat.OpenXml.Math.OfficeMath or DocumentFormat.OpenXml.Math.Paragraph:
                    target.Add(Opaque(e, "[Denklem]"));
                    _result.Limitations.Add("Denklemler korunur, ancak burada yalnızca yer tutucu olarak görünür.");
                    break;
                case CustomXmlRun or OpenXmlUnknownElement: ReadInlines(e, target, owner, part, link, field); break;
            }
        }
    }

    private static void MarkField(List<Inline> target, int from, string code)
    {
        var name = code.Trim().Split(' ')[0].ToUpperInvariant();
        if (name is not ("PAGE" or "NUMPAGES")) return;
        for (var i = from; i < target.Count; i++)
            if (target[i] is TextRun t) target[i] = t with { Field = name };
    }

    private void ReadRun(Run r, List<Inline> target, Paragraph owner, OpenXmlPart part, string? link, FieldState field)
    {
        var format = Styles.Resolve(owner, r.RunProperties) with { Link = link };
        if (Styles.IsHidden(r)) return;
        foreach (var e in r.ChildElements)
        {
            switch (e)
            {
                case FieldChar fc:
                    if (fc.FieldCharType?.InnerText == "begin") { field.Depth++; field.InCode = true; field.Code = ""; }
                    else if (fc.FieldCharType?.InnerText == "separate") field.InCode = false;
                    else if (fc.FieldCharType?.InnerText == "end") { field.Depth = Math.Max(0, field.Depth - 1); field.InCode = false; field.Code = ""; }
                    break;
                case FieldCode code: field.Code += code.Text; break;
                case Text t when !(field.InCode && field.Depth > 0):
                    var run = format with { Text = t.Text };
                    if (field.Depth > 0)
                    {
                        var name = field.Code.Trim().Split(' ')[0].ToUpperInvariant();
                        if (name is "PAGE" or "NUMPAGES") run = run with { Field = name };
                    }
                    target.Add(run);
                    break;
                case TabChar or PositionalTab: target.Add(format with { Text = "\t" }); break;
                case Break { Type.InnerText: "page" }: target.Add(new PageBreakRun()); break;
                case Break or CarriageReturn: target.Add(format with { Text = "\n" }); break;
                case NoBreakHyphen: target.Add(format with { Text = "\u2011" }); break;
                case SymbolChar s: target.Add(format with { Text = Symbol(s) }); break;
                case Drawing d: ReadDrawing(d, target, part); break;
                case Picture v: ReadVml(v, target, part); break;
                case EmbeddedObject o: target.Add(Opaque(o, "[Gömülü nesne]")); break;
                case AlternateContent ac:
                    if (ac.Descendants<Drawing>().FirstOrDefault() is { } alt && HasPicture(alt)) ReadDrawing(alt, target, part, ac);
                    else
                    {
                        var inner = string.Join(" ", (ac.GetFirstChild<AlternateContentChoice>() ?? (OpenXmlElement)ac).Descendants<Text>().Select(t => t.Text)).Trim();
                        target.Add(Opaque(ac, inner.Length > 0 ? inner : "[Şekil]"));
                        _result.Limitations.Add("Metin kutuları ve şekiller korunur; burada yalnızca metinleri görünür.");
                    }
                    break;
                case FootnoteReference or EndnoteReference:
                    target.Add(Opaque(e, "*"));
                    _result.Limitations.Add("Dipnotlar korunur, ancak burada yalnızca * işaretiyle görünür.");
                    break;
            }
        }
    }

    private static string Symbol(SymbolChar s)
    {
        if (!int.TryParse(s.Char?.Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) return "";
        return (code & 0xFF) switch { 0xFC or 0xFE => "✓", 0xB7 or 0xA7 => "•", 0xE0 => "→", 0xFB => "✗", _ => code < 0xF000 ? ((char)code).ToString() : "▪" };
    }

    private static bool HasPicture(Drawing d) => d.Descendants<A.Blip>().Any(b => b.Embed?.Value is not null);

    private void ReadDrawing(Drawing d, List<Inline> target, OpenXmlPart part, OpenXmlElement? keep = null)
    {
        var original = keep ?? d;
        var ext = d.Descendants<WP.Extent>().FirstOrDefault();
        double w = (ext?.Cx?.Value ?? 0) / 12700.0, h = (ext?.Cy?.Value ?? 0) / 12700.0;
        var blip = d.Descendants<A.Blip>().FirstOrDefault();
        if (blip?.Embed?.Value is { } id && d.Descendants<A.Blip>().Count() == 1 && PartBytes(part, id) is { } data)
        {
            target.Add(new ImageRun(data, w, h) { SourceId = Remember(original) });
            return;
        }
        var chart = d.Descendants<DocumentFormat.OpenXml.Drawing.Charts.ChartReference>().Any();
        target.Add(Opaque(original, chart ? "[Grafik]" : "[Şekil]"));
        if (chart) _result.Limitations.Add("Grafikler korunur, ancak burada yalnızca yer tutucu olarak görünür.");
    }

    private void ReadVml(Picture v, List<Inline> target, OpenXmlPart part)
    {
        var data = v.Descendants<V.ImageData>().FirstOrDefault();
        if ((data?.RelationshipId?.Value ?? Orphan(v, part)) is not { } id || PartBytes(part, id) is not { } bytes)
        {
            target.Add(Opaque(v, "[Şekil]"));
            return;
        }
        double w = 0, h = 0;
        foreach (var item in (v.Descendants<V.Shape>().FirstOrDefault()?.Style?.Value ?? "").Split(';'))
        {
            var kv = item.Split(':');
            if (kv.Length != 2 || !kv[1].EndsWith("pt") || !double.TryParse(kv[1][..^2], CultureInfo.InvariantCulture, out var pt)) continue;
            if (kv[0].Trim() == "width") w = pt;
            else if (kv[0].Trim() == "height") h = pt;
        }
        target.Add(new ImageRun(bytes, w, h) { SourceId = Remember(v) });
    }

    /// <summary>
    /// The DOC translator sometimes stores a picture without linking its shape to it. When the number of unlinked shapes
    /// and unused pictures is the same, they are matched in document order.
    /// </summary>
    private string? Orphan(Picture v, OpenXmlPart part)
    {
        if (part is not MainDocumentPart main) return null;
        var shapes = main.Document!.Descendants<Picture>().Where(p => !p.Descendants<V.ImageData>().Any(d => d.RelationshipId?.Value is not null)).ToList();
        var used = main.Document.Descendants().SelectMany(e => e.GetAttributes()).Where(a => a.NamespaceUri.EndsWith("/relationships")).Select(a => a.Value).ToHashSet();
        var free = main.Parts.Where(p => p.OpenXmlPart is ImagePart && !used.Contains(p.RelationshipId)).Select(p => p.RelationshipId).ToList();
        return shapes.Count == free.Count && shapes.IndexOf(v) is >= 0 and var i ? free[i] : null;
    }

    private static byte[]? PartBytes(OpenXmlPart part, string id)
    {
        try
        {
            if (part.GetPartById(id) is not ImagePart image) return null;
            using var s = image.GetStream(FileMode.Open, FileAccess.Read);
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private ObjectRun Opaque(OpenXmlElement e, string label) => new(label) { SourceId = Remember(e) };

    private string Remember(OpenXmlElement e)
    {
        var id = "o" + _objectCounter++;
        Objects[id] = e;
        return id;
    }

    internal static void MergeRuns(List<Inline> inlines)
    {
        for (var i = inlines.Count - 1; i > 0; i--)
            if (inlines[i] is TextRun b && inlines[i - 1] is TextRun a && a.SameFormat(b))
            {
                inlines[i - 1] = a with { Text = a.Text + b.Text };
                inlines.RemoveAt(i);
            }
        inlines.RemoveAll(i => i is TextRun { Text.Length: 0 });
    }

    // ---- tables ---------------------------------------------------------------------------------------------------

    private TableBlock ReadTable(Table t, OpenXmlPart part)
    {
        var b = new TableBlock { SourceId = _tableIds.GetValueOrDefault(t) };
        foreach (var g in t.GetFirstChild<TableGrid>()?.Elements<GridColumn>() ?? [])
            b.ColumnWidths.Add(double.TryParse(g.Width?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var w) ? w / 20 : 72);
        b.Borders = Styles.HasBorders(t);
        foreach (var r in t.Descendants<DocumentFormat.OpenXml.Wordprocessing.TableRow>().Where(r => r.Ancestors<Table>().First() == t))
        {
            var row = new TableRow
            {
                IsHeader = r.TableRowProperties?.GetFirstChild<TableHeader>() is not null,
                MinHeight = (r.TableRowProperties?.GetFirstChild<TableRowHeight>()?.Val?.Value ?? 0) / 20.0
            };
            foreach (var c in r.Descendants<DocumentFormat.OpenXml.Wordprocessing.TableCell>().Where(c => c.Ancestors<DocumentFormat.OpenXml.Wordprocessing.TableRow>().First() == r))
            {
                var tcp = c.TableCellProperties;
                var cell = new TableCell
                {
                    ColumnSpan = Math.Max(1, tcp?.GridSpan?.Val?.Value ?? 1),
                    ContinuesAbove = tcp?.VerticalMerge is { } vm && vm.Val?.InnerText is null or "continue",
                    Fill = DocxStyles.Hex(tcp?.Shading?.Fill?.Value)
                };
                ReadBlocks(c, cell.Blocks, part);
                row.Cells.Add(cell);
            }
            if (row.Cells.Count > 0) b.Rows.Add(row);
        }
        return b;
    }
}

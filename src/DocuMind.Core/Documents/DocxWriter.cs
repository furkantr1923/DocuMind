using System.Globalization;
using DocuMind.Core.Common;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using SkiaSharp;
using A = DocumentFormat.OpenXml.Drawing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using WP = DocumentFormat.OpenXml.Drawing.Wordprocessing;

namespace DocuMind.Core.Documents;

/// <summary>
/// Saves an edited <see cref="RichDocument"/> back into a copy of the original DOCX. Paragraphs that did not change keep
/// their XML byte for byte, and headers, footers, styles, charts and other parts are never touched.
/// </summary>
public sealed class DocxWriter
{
    private readonly WordprocessingDocument _word;
    private readonly MainDocumentPart _main;
    private readonly DocxReader _source;
    private readonly HashSet<string> _used = [];
    private readonly Dictionary<string, Block> _originals = [];
    private int _bulletNum, _numberNum;
    private uint _imageId = 9000;

    public static void Save(string sourcePath, RichDocument edited, string destination)
        => SafePaths.WriteAtomically(destination, temp =>
        {
            File.Copy(sourcePath, temp, true);
            File.SetAttributes(temp, FileAttributes.Normal);
            using var word = WordprocessingDocument.Open(temp, true);
            new DocxWriter(word).Apply(edited);
        });

    /// <summary>Creates a fresh DOCX from the model.</summary>
    public static void CreateNew(RichDocument document, string destination)
    {
        var blank = TempFiles.NewFile(".docx");
        try
        {
            CreateBlank(blank, document.Page);
            Save(blank, document, destination);
        }
        finally { TempFiles.TryDelete(blank); }
    }

    private DocxWriter(WordprocessingDocument word)
    {
        _word = word;
        _main = word.MainDocumentPart!;
        _source = new DocxReader(word);
    }

    private void Apply(RichDocument edited)
    {
        var original = _source.Read();
        Index(original.Blocks);
        Sync(_main.Document!.Body!, original.Blocks, edited.Blocks);
        _main.Document.Save();
    }

    private void Index(IEnumerable<Block> blocks)
    {
        foreach (var b in blocks)
        {
            if (b.SourceId is { } id) _originals[id] = b;
            if (b is TableBlock t) foreach (var c in t.Rows.SelectMany(r => r.Cells)) Index(c.Blocks);
        }
    }

    private OpenXmlElement? ElementOf(string? id) => id is null ? null
        : _source.Paragraphs.TryGetValue(id, out var p) ? p
        : _source.Tables.GetValueOrDefault(id);

    private void Sync(OpenXmlElement container, List<Block> before, List<Block> after)
    {
        var order = new Dictionary<string, int>();
        foreach (var b in before) if (b.SourceId is { } id) order[id] = order.Count;

        OpenXmlElement? anchor = null;
        var lastIndex = -1;
        foreach (var block in after)
        {
            // An id can show up twice when the user splits or duplicates a paragraph: only the first one is the original.
            var known = block.SourceId is { } id && order.ContainsKey(id) && _used.Add(id) ? ElementOf(id) : null;
            if (known is not null && known.GetType() == (block is TableBlock ? typeof(Table) : typeof(Paragraph)))
            {
                if (order[block.SourceId!] < lastIndex) // moved up or down by the user
                {
                    known.Remove();
                    Insert(container, anchor, known);
                }
                else lastIndex = order[block.SourceId!];
                if (block is ParagraphBlock pb) Update((Paragraph)known, (ParagraphBlock)_originals[block.SourceId!], pb);
                else SyncTable((Table)known, (TableBlock)_originals[block.SourceId!], (TableBlock)block);
                anchor = known;
            }
            else
            {
                var template = block.SourceId is { } dup ? ElementOf(dup) as Paragraph : null;
                OpenXmlElement created = block is ParagraphBlock pb ? NewParagraph(pb, template) : NewTable((TableBlock)block);
                Insert(container, anchor, created);
                anchor = created;
            }
        }
        foreach (var b in before)
            if (b.SourceId is { } id && !_used.Contains(id)) ElementOf(id)?.Remove();
    }

    private static void Insert(OpenXmlElement container, OpenXmlElement? anchor, OpenXmlElement e)
    {
        if (anchor is not null) { anchor.InsertAfterSelf(e); return; }
        var first = container.ChildElements.FirstOrDefault(c => c is Paragraph or Table or SdtBlock or SectionProperties);
        if (first is not null) first.InsertBeforeSelf(e);
        else container.AppendChild(e);
    }

    // ---- paragraphs -----------------------------------------------------------------------------------------------

    private void Update(Paragraph p, ParagraphBlock before, ParagraphBlock after)
    {
        var layout = Layout(before) != Layout(after);
        var content = !SameContent(before, after);
        if (!layout && !content) return;
        if (layout) SetLayout(p, before, after);
        if (content || layout && before.Heading != after.Heading) SetContent(p, after);
    }

    private static (TextAlign, int, ListKind, int) Layout(ParagraphBlock p)
        => (p.Align, p.Heading, p.List, p.List == ListKind.None ? 0 : p.ListLevel);

    internal static bool SameContent(ParagraphBlock a, ParagraphBlock b)
    {
        List<Inline> x = Normalize(a), y = Normalize(b);
        return x.Count == y.Count && x.Zip(y).All(t => t.First switch
        {
            TextRun r => t.Second is TextRun s && r.Text == s.Text && r.SameFormat(s),
            PageBreakRun => t.Second is PageBreakRun,
            _ => t.First.SourceId is not null && t.First.SourceId == t.Second.SourceId
        });
    }

    private static List<Inline> Normalize(ParagraphBlock p)
    {
        var list = p.Inlines.Select(i => i is TextRun t
            ? t with { Size = Math.Round(t.Size * 2) / 2, Color = NullIfBlack(t.Color), Field = null, SourceId = null }
            : i).ToList();
        DocxReader.MergeRuns(list);
        return list;
    }

    private static string? NullIfBlack(string? c) => c is null or "#000000" ? null : c;

    private void SetLayout(Paragraph p, ParagraphBlock? before, ParagraphBlock after)
    {
        var ppr = p.ParagraphProperties ??= new ParagraphProperties();
        if (before?.Heading != after.Heading && (after.Heading > 0 || before is { Heading: > 0 }))
        {
            if (after.Heading > 0) ppr.ParagraphStyleId = new ParagraphStyleId { Val = HeadingStyle(after.Heading) };
            else ppr.ParagraphStyleId = null;
        }
        if (before?.Align != after.Align)
            ppr.Justification = new Justification
            {
                Val = after.Align switch
                {
                    TextAlign.Center => JustificationValues.Center,
                    TextAlign.Right => JustificationValues.Right,
                    TextAlign.Justify => JustificationValues.Both,
                    _ => JustificationValues.Left
                }
            };
        if (before?.List != after.List || after.List != ListKind.None && before?.ListLevel != after.ListLevel)
        {
            if (after.List == ListKind.None)
            {
                // Zero explicitly switches off numbering that comes from the style.
                ppr.NumberingProperties = before is { List: not ListKind.None }
                    ? new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = 0 }) : null;
            }
            else
            {
                var keep = before?.List == after.List ? ppr.NumberingProperties?.NumberingId?.Val?.Value : null;
                ppr.NumberingProperties = new NumberingProperties(
                    new NumberingLevelReference { Val = Math.Clamp(after.ListLevel, 0, 8) },
                    new NumberingId { Val = keep ?? ListNumber(after.List) });
                ppr.Indentation = null;
            }
        }
    }

    private Paragraph NewParagraph(ParagraphBlock b, Paragraph? template)
    {
        var p = new Paragraph();
        if (template?.ParagraphProperties is { } inherited)
        {
            p.ParagraphProperties = (ParagraphProperties)inherited.CloneNode(true);
            p.ParagraphProperties.SectionProperties = null;
            SetLayout(p, (ParagraphBlock)_originals[b.SourceId!], b);
        }
        else SetLayout(p, new ParagraphBlock(), b);
        if (b.PageBreakBefore && template is null) p.ParagraphProperties!.PageBreakBefore = new PageBreakBefore();
        if (b.Shading is { } fill && template is null)
            p.ParagraphProperties!.Shading = new Shading { Val = ShadingPatternValues.Clear, Fill = fill.TrimStart('#') };
        SetContent(p, b);
        return p;
    }

    private void SetContent(Paragraph p, ParagraphBlock b)
    {
        var bookmarks = p.ChildElements.Where(e => e is BookmarkStart or BookmarkEnd).ToList();
        var originals = b.Inlines.Where(i => i.SourceId is not null && _source.Objects.ContainsKey(i.SourceId))
            .ToDictionary(i => i, i => _source.Objects[i.SourceId!].CloneNode(true), ReferenceEqualityComparer.Instance as IEqualityComparer<Inline>);
        foreach (var e in p.ChildElements.Where(e => e is not ParagraphProperties).ToList()) e.Remove();
        foreach (var s in bookmarks.OfType<BookmarkStart>()) p.AppendChild(s);

        var baseline = _source.Styles.Resolve(p, null);
        var inlines = b.Inlines.ToList();
        if (p.ParagraphProperties?.SectionProperties is not null && inlines.LastOrDefault() is PageBreakRun) inlines.RemoveAt(inlines.Count - 1);
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case TextRun { Text.Length: > 0 } t:
                    var run = MakeRun(t, baseline);
                    if (t.Link is { } link && Uri.TryCreate(link, UriKind.Absolute, out var uri))
                        p.AppendChild(new Hyperlink(run) { Id = _main.AddHyperlinkRelationship(uri, true).Id });
                    else p.AppendChild(run);
                    break;
                case PageBreakRun: p.AppendChild(new Run(new Break { Type = BreakValues.Page })); break;
                case ImageRun or ObjectRun when originals.TryGetValue(inline, out var xml):
                    p.AppendChild(xml is DocumentFormat.OpenXml.Math.OfficeMath or DocumentFormat.OpenXml.Math.Paragraph ? xml : new Run(xml));
                    break;
                case ImageRun image: p.AppendChild(new Run(MakeDrawing(image))); break;
                case ObjectRun o: p.AppendChild(MakeRun(new TextRun(o.Label) { Font = baseline.Font, Size = baseline.Size }, baseline)); break;
            }
        }
        foreach (var e in bookmarks.OfType<BookmarkEnd>()) p.AppendChild(e);
    }

    private static Run MakeRun(TextRun t, TextRun baseline)
    {
        var pr = new RunProperties();
        if (!string.Equals(t.Font, baseline.Font, StringComparison.OrdinalIgnoreCase))
            pr.RunFonts = new RunFonts { Ascii = t.Font, HighAnsi = t.Font, ComplexScript = t.Font };
        if (t.Bold != baseline.Bold) pr.Bold = new Bold { Val = t.Bold };
        if (t.Italic != baseline.Italic) pr.Italic = new Italic { Val = t.Italic };
        if (t.Strike != baseline.Strike) pr.Strike = new Strike { Val = t.Strike };
        if (NullIfBlack(t.Color) != NullIfBlack(baseline.Color)) pr.Color = new Color { Val = (t.Color ?? "#000000").TrimStart('#') };
        if (Math.Abs(t.Size - baseline.Size) > 0.2)
        {
            var half = Math.Round(t.Size * 2).ToString(CultureInfo.InvariantCulture);
            pr.FontSize = new FontSize { Val = half };
            pr.FontSizeComplexScript = new FontSizeComplexScript { Val = half };
        }
        if (t.Underline != baseline.Underline) pr.Underline = new Underline { Val = t.Underline ? UnderlineValues.Single : UnderlineValues.None };
        if (t.Highlight != baseline.Highlight)
            pr.Shading = new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = t.Highlight?.TrimStart('#') ?? "auto" };
        if (t.Superscript || t.Subscript)
            pr.VerticalTextAlignment = new VerticalTextAlignment { Val = t.Superscript ? VerticalPositionValues.Superscript : VerticalPositionValues.Subscript };

        var run = new Run();
        if (pr.HasChildren) run.RunProperties = pr;
        var start = 0;
        for (var i = 0; i <= t.Text.Length; i++)
        {
            if (i < t.Text.Length && t.Text[i] is not ('\n' or '\t')) continue;
            if (i > start) run.AppendChild(new Text(CleanXml(t.Text[start..i])) { Space = SpaceProcessingModeValues.Preserve });
            if (i < t.Text.Length) run.AppendChild<OpenXmlElement>(t.Text[i] == '\n' ? new Break() : new TabChar());
            start = i + 1;
        }
        return run;
    }

    private static string CleanXml(string s) => s.All(System.Xml.XmlConvert.IsXmlChar) ? s
        : string.Concat(s.Where((c, i) => System.Xml.XmlConvert.IsXmlChar(c) || char.IsSurrogate(c)));

    private Drawing MakeDrawing(ImageRun image)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(image.Data)) ?? throw new DocuMindException("Eklenen görsel okunamadı.");
        var data = image.Data;
        PartTypeInfo type;
        if (codec.EncodedFormat == SKEncodedImageFormat.Jpeg) type = ImagePartType.Jpeg;
        else
        {
            type = ImagePartType.Png;
            if (codec.EncodedFormat != SKEncodedImageFormat.Png)
            {
                using var bmp = SKBitmap.Decode(data);
                data = SKImage.FromBitmap(bmp).Encode(SKEncodedImageFormat.Png, 100).ToArray();
            }
        }
        double w = image.Width > 0 ? image.Width : codec.Info.Width * 0.75, h = image.Height > 0 ? image.Height : codec.Info.Height * 0.75;
        var part = _main.AddImagePart(type);
        using (var s = new MemoryStream(data)) part.FeedData(s);
        long cx = (long)(w * 12700), cy = (long)(h * 12700);
        var id = _imageId++;
        return new Drawing(new WP.Inline(
            new WP.Extent { Cx = cx, Cy = cy },
            new WP.DocProperties { Id = id, Name = $"Görsel {id}" },
            new A.Graphic(new A.GraphicData(new PIC.Picture(
                new PIC.NonVisualPictureProperties(new PIC.NonVisualDrawingProperties { Id = id, Name = $"gorsel{id}" }, new PIC.NonVisualPictureDrawingProperties()),
                new PIC.BlipFill(new A.Blip { Embed = _main.GetIdOfPart(part) }, new A.Stretch(new A.FillRectangle())),
                new PIC.ShapeProperties(new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = cx, Cy = cy }),
                    new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
        { DistanceFromTop = 0, DistanceFromBottom = 0, DistanceFromLeft = 0, DistanceFromRight = 0 });
    }

    // ---- tables ---------------------------------------------------------------------------------------------------

    private void SyncTable(Table t, TableBlock before, TableBlock after)
    {
        var rows = t.Descendants<DocumentFormat.OpenXml.Wordprocessing.TableRow>().Where(r => r.Ancestors<Table>().First() == t).ToList();
        var bi = 0;
        var matched = new HashSet<int>();
        for (var i = 0; i < after.Rows.Count; i++)
        {
            // Rows are matched by the ids of the paragraphs they contain, so inserting or deleting rows is safe.
            var found = -1;
            for (var j = bi; j < before.Rows.Count && found < 0; j++)
                if (SharesParagraph(before.Rows[j], after.Rows[i])) found = j;
            if (found >= 0 && found < rows.Count && before.Rows[found].Cells.Count == after.Rows[i].Cells.Count)
            {
                bi = found + 1;
                matched.Add(found);
                var cells = CellsOf(rows[found]);
                for (var c = 0; c < cells.Count && c < after.Rows[i].Cells.Count; c++)
                {
                    Sync(cells[c], before.Rows[found].Cells[c].Blocks, after.Rows[i].Cells[c].Blocks);
                    EnsureParagraph(cells[c]);
                }
            }
            else
            {
                var row = NewRow(after.Rows[i], bi > 0 && bi <= rows.Count ? rows[bi - 1] : null);
                if (bi > 0 && bi <= rows.Count) rows[bi - 1].InsertAfterSelf(row);
                else if (rows.Count > 0) rows[0].InsertBeforeSelf(row);
                else t.AppendChild(row);
            }
        }
        for (var i = 0; i < rows.Count; i++) if (!matched.Contains(i)) rows[i].Remove();
        if (!t.Descendants<DocumentFormat.OpenXml.Wordprocessing.TableRow>().Any()) t.Remove();
    }

    private static bool SharesParagraph(TableRow a, TableRow b)
    {
        var ids = Ids(a).ToHashSet();
        return Ids(b).Any(ids.Contains);
        static IEnumerable<string> Ids(TableRow r) => r.Cells.SelectMany(c => c.Blocks).Select(x => x.SourceId).OfType<string>();
    }

    private static List<DocumentFormat.OpenXml.Wordprocessing.TableCell> CellsOf(OpenXmlElement row)
        => row.Descendants<DocumentFormat.OpenXml.Wordprocessing.TableCell>()
            .Where(c => c.Ancestors<DocumentFormat.OpenXml.Wordprocessing.TableRow>().First() == row).ToList();

    private static void EnsureParagraph(OpenXmlElement cell)
    {
        if (cell.LastChild is not Paragraph) cell.AppendChild(new Paragraph()); // required by the format
    }

    private DocumentFormat.OpenXml.Wordprocessing.TableRow NewRow(TableRow r, DocumentFormat.OpenXml.Wordprocessing.TableRow? like)
    {
        var row = new DocumentFormat.OpenXml.Wordprocessing.TableRow();
        if (r.IsHeader) row.TableRowProperties = new TableRowProperties(new TableHeader());
        var templates = like is null ? [] : CellsOf(like);
        for (var i = 0; i < r.Cells.Count; i++)
        {
            var c = r.Cells[i];
            var cell = new DocumentFormat.OpenXml.Wordprocessing.TableCell();
            if (i < templates.Count && templates[i].TableCellProperties is { } tp)
            {
                cell.TableCellProperties = (TableCellProperties)tp.CloneNode(true);
                cell.TableCellProperties.VerticalMerge = null;
            }
            else
            {
                cell.TableCellProperties = new TableCellProperties();
                if (c.ColumnSpan > 1) cell.TableCellProperties.GridSpan = new GridSpan { Val = c.ColumnSpan };
                if (c.Fill is { } f) cell.TableCellProperties.Shading = new Shading { Val = ShadingPatternValues.Clear, Fill = f.TrimStart('#') };
            }
            foreach (var b in c.Blocks) cell.AppendChild(b is ParagraphBlock p ? NewParagraph(p, null) : (OpenXmlElement)NewTable((TableBlock)b));
            EnsureParagraph(cell);
            row.AppendChild(cell);
        }
        return row;
    }

    private Table NewTable(TableBlock b)
    {
        static T Line<T>() where T : BorderType, new() => new() { Val = BorderValues.Single, Size = 4, Space = 0, Color = "9AA0A6" };
        var props = new TableProperties(new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct });
        if (b.Borders)
            props.AppendChild(new TableBorders(Line<TopBorder>(), Line<LeftBorder>(), Line<BottomBorder>(), Line<RightBorder>(),
                Line<InsideHorizontalBorder>(), Line<InsideVerticalBorder>()));
        var t = new Table(props);
        var columns = Math.Max(1, b.Rows.Select(r => r.Cells.Sum(c => c.ColumnSpan)).DefaultIfEmpty(1).Max());
        var grid = new TableGrid();
        for (var i = 0; i < columns; i++)
            grid.AppendChild(new GridColumn { Width = ((int)((i < b.ColumnWidths.Count ? b.ColumnWidths[i] : 450.0 / columns) * 20)).ToString(CultureInfo.InvariantCulture) });
        t.AppendChild(grid);
        foreach (var r in b.Rows) t.AppendChild(NewRow(r, null));
        return t;
    }

    // ---- styles and lists -----------------------------------------------------------------------------------------

    private string HeadingStyle(int level)
    {
        if (_source.Styles.StyleIdForHeading(level) is { } existing) return existing;
        var id = "DocuMindBaslik" + level;
        var part = _main.StyleDefinitionsPart ?? _main.AddNewPart<StyleDefinitionsPart>();
        part.Styles ??= new Styles();
        if (!part.Styles.Elements<Style>().Any(s => s.StyleId?.Value == id)) part.Styles.AppendChild(MakeHeading(id, level));
        return id;
    }

    private static Style MakeHeading(string id, int level)
    {
        var size = level switch { 1 => 40, 2 => 32, 3 => 26, _ => 23 };
        return new Style(
            new StyleName { Val = "heading " + level },
            new BasedOn { Val = "Normal" },
            new NextParagraphStyle { Val = "Normal" },
            new PrimaryStyle(),
            new StyleParagraphProperties(new KeepNext(), new SpacingBetweenLines { Before = level == 1 ? "360" : "240", After = "100" }, new OutlineLevel { Val = level - 1 }),
            new StyleRunProperties(new Bold(), new Color { Val = "1F2937" }, new FontSize { Val = size.ToString(CultureInfo.InvariantCulture) }))
        { Type = StyleValues.Paragraph, StyleId = id };
    }

    private int ListNumber(ListKind kind)
    {
        ref var slot = ref kind == ListKind.Bullet ? ref _bulletNum : ref _numberNum;
        if (slot != 0) return slot;
        var part = _main.NumberingDefinitionsPart ?? _main.AddNewPart<NumberingDefinitionsPart>();
        var numbering = part.Numbering ??= new Numbering();
        var abstractId = numbering.Elements<AbstractNum>().Select(a => a.AbstractNumberId?.Value ?? 0).DefaultIfEmpty(0).Max() + 1;
        var numId = numbering.Elements<NumberingInstance>().Select(a => a.NumberID?.Value ?? 0).DefaultIfEmpty(0).Max() + 1;

        var def = new AbstractNum(new MultiLevelType { Val = MultiLevelValues.HybridMultilevel }) { AbstractNumberId = abstractId };
        for (var i = 0; i < 9; i++)
            def.AppendChild(new Level(
                new StartNumberingValue { Val = 1 },
                new NumberingFormat { Val = kind == ListKind.Bullet ? NumberFormatValues.Bullet : NumberFormatValues.Decimal },
                new LevelText { Val = kind == ListKind.Bullet ? (i % 3) switch { 0 => "•", 1 => "◦", _ => "▪" } : $"%{i + 1}." },
                new LevelJustification { Val = LevelJustificationValues.Left },
                new PreviousParagraphProperties(new Indentation { Left = (720 * (i + 1)).ToString(CultureInfo.InvariantCulture), Hanging = "360" }))
            { LevelIndex = i });

        // The schema wants every abstractNum before the first num.
        if (numbering.Elements<NumberingInstance>().FirstOrDefault() is { } firstNum) firstNum.InsertBeforeSelf(def);
        else numbering.AppendChild(def);
        numbering.AppendChild(new NumberingInstance(new AbstractNumId { Val = abstractId }) { NumberID = numId });
        return slot = numId;
    }

    private static void CreateBlank(string path, PageSetup page)
    {
        using var word = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = word.AddMainDocumentPart();
        static uint Tw(double pt) => (uint)Math.Round(pt * 20);
        main.Document = new Document(new Body(new SectionProperties(
            new PageSize { Width = Tw(page.Width), Height = Tw(page.Height) },
            new PageMargin { Left = Tw(page.Left), Right = Tw(page.Right), Top = (int)Tw(page.Top), Bottom = (int)Tw(page.Bottom), Header = 708, Footer = 708, Gutter = 0 })));
        var styles = main.AddNewPart<StyleDefinitionsPart>();
        styles.Styles = new Styles(
            new DocDefaults(
                new RunPropertiesDefault(new RunPropertiesBaseStyle(
                    new RunFonts { Ascii = "Calibri", HighAnsi = "Calibri", ComplexScript = "Calibri" },
                    new FontSize { Val = "22" }, new Languages { Val = "tr-TR" })),
                new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(new SpacingBetweenLines { After = "120", Line = "264", LineRule = LineSpacingRuleValues.Auto }))),
            new Style(new StyleName { Val = "Normal" }, new PrimaryStyle()) { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true });
        for (var i = 1; i <= 4; i++) styles.Styles.AppendChild(MakeHeading("Heading" + i, i));
        word.PackageProperties.Creator = "DocuMind";
        word.PackageProperties.Created = DateTime.UtcNow;
    }
}

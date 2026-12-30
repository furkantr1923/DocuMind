using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocuMind.App.Services;
using DocuMind.Core.Documents;
using Block = DocuMind.Core.Documents.Block;
using Inline = DocuMind.Core.Documents.Inline;
using TableCell = DocuMind.Core.Documents.TableCell;
using TableRow = DocuMind.Core.Documents.TableRow;

namespace DocuMind.App.Viewers;

/// <summary>Translates between <see cref="RichDocument"/> and WPF's FlowDocument, which provides on-screen editing.</summary>
internal static class FlowBridge
{
    private const double Px = 96.0 / 72;

    /// <summary>Source id and data of an embedded object, kept on its container while the user edits around it.</summary>
    private sealed record Token(Inline Inline);

    // ---- model → screen -------------------------------------------------------------------------------------------

    public static FlowDocument Build(RichDocument doc, bool dark = false)
    {
        var flow = new FlowDocument
        {
            PagePadding = new Thickness(0),
            Background = dark ? Brushes.Transparent : Brushes.White, Foreground = dark ? Ui.Brush("Text") : Brushes.Black,
            FontFamily = Family("Calibri"), FontSize = 11 * Px, TextAlignment = TextAlignment.Left, IsOptimalParagraphEnabled = false, IsHyphenationEnabled = false
        };
        AddBlocks(doc.Blocks, flow.Blocks, dark);
        if (flow.Blocks.Count == 0) flow.Blocks.Add(new Paragraph());
        return flow;
    }

    private static void AddBlocks(IReadOnlyList<Block> source, BlockCollection target, bool dark)
    {
        for (var i = 0; i < source.Count; i++)
        {
            if (source[i] is ParagraphBlock { List: not ListKind.None } first)
            {
                var j = i;
                while (j < source.Count && source[j] is ParagraphBlock p && p.List != ListKind.None
                       && (p.ListLevel > first.ListLevel || p.List == first.List && p.ListId == first.ListId)) j++;
                target.Add(BuildList(source.Skip(i).Take(j - i).Cast<ParagraphBlock>().ToList(), dark));
                i = j - 1;
            }
            else if (source[i] is ParagraphBlock para) target.Add(BuildParagraph(para, dark));
            else if (source[i] is TableBlock t) target.Add(BuildTable(t, dark));
        }
    }

    private static List BuildList(List<ParagraphBlock> items, bool dark)
    {
        var level = items[0].ListLevel;
        var list = new List
        {
            MarkerStyle = items[0].List == ListKind.Bullet ? (level % 3) switch { 0 => TextMarkerStyle.Disc, 1 => TextMarkerStyle.Circle, _ => TextMarkerStyle.Square } : TextMarkerStyle.Decimal,
            StartIndex = Math.Max(1, items[0].ListNumber), Margin = new Thickness(0), Padding = new Thickness(28, 0, 0, 0), MarkerOffset = 8
        };
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].ListLevel > level && list.ListItems.LastListItem is { } parent)
            {
                var j = i;
                while (j < items.Count && items[j].ListLevel > level) j++;
                parent.Blocks.Add(BuildList(items.GetRange(i, j - i), dark));
                i = j - 1;
                continue;
            }
            list.ListItems.Add(new ListItem(BuildParagraph(items[i], dark)));
        }
        return list;
    }

    private static Paragraph BuildParagraph(ParagraphBlock b, bool dark)
    {
        var first = b.Inlines.OfType<TextRun>().FirstOrDefault();
        var size = (first?.Size ?? 11) * Px;
        var inList = b.List != ListKind.None;
        var p = new Paragraph
        {
            Tag = b.SourceId, FontSize = size,
            Margin = new Thickness(inList ? 0 : Math.Min(b.IndentLeft, 300) * Px, b.SpaceBefore * Px, b.IndentRight * Px, b.SpaceAfter * Px), TextIndent = inList ? 0 : b.FirstLine * Px,
            TextAlignment = b.Align switch { TextAlign.Center => TextAlignment.Center, TextAlign.Right => TextAlignment.Right, TextAlign.Justify => TextAlignment.Justify, _ => TextAlignment.Left },
            LineHeight = Math.Max(1, size * 1.22 * Math.Clamp(b.LineSpacing, 0.8, 3)), LineStackingStrategy = b.Inlines.Any(i => i is ImageRun) ? LineStackingStrategy.MaxHeight : LineStackingStrategy.BlockLineHeight
        };
        if (b.Heading > 0) SetHeading(p, b.Heading);
        if (first is not null) p.FontFamily = Family(first.Font);
        if (b.Inlines.OfType<TextRun>().Any(r => r.Size * Px > size + 1)) p.LineStackingStrategy = LineStackingStrategy.MaxHeight;
        if (b.Shading is { } s && !dark) { p.Background = Fill(s); p.Padding = new Thickness(6, 3, 6, 3); }
        else if (b.Shading is not null) { p.Background = Ui.Brush("Bg"); p.Padding = new Thickness(10, 5, 10, 5); }
        if (b.RuleBelow) { p.BorderBrush = dark ? Ui.Brush("LineStrong") : Brushes.Silver; p.BorderThickness = new Thickness(0, 0, 0, 1); p.Padding = new Thickness(p.Padding.Left, p.Padding.Top, 0, 4); }
        foreach (var i in b.Inlines) p.Inlines.Add(BuildInline(i, dark));
        return p;
    }

    public static readonly DependencyProperty HeadingProperty = DependencyProperty.RegisterAttached("Heading", typeof(int), typeof(FlowBridge), new PropertyMetadata(0));
    public static void SetHeading(DependencyObject o, int level) => o.SetValue(HeadingProperty, level);
    public static int GetHeading(DependencyObject o) => (int)o.GetValue(HeadingProperty);

    /// <summary>The requested font, then a metric-compatible one shipped with DocuMind when it is not installed.</summary>
    public static FontFamily Family(string name) => new(BundledFonts, $"{name}, ./#{Core.Documents.Fonts.SubstituteName(name)}");
    private static readonly Uri BundledFonts = new(Path.Combine(Core.Common.AppPaths.BundledAssets, "fonts") + Path.DirectorySeparatorChar);

    private static System.Windows.Documents.Inline BuildInline(Inline i, bool dark)
    {
        switch (i)
        {
            case TextRun t:
                Span span = new();
                var lines = t.Text.Split('\n');
                for (var k = 0; k < lines.Length; k++)
                {
                    if (k > 0) span.Inlines.Add(new LineBreak());
                    if (lines[k].Length > 0) span.Inlines.Add(new Run(lines[k]));
                }
                System.Windows.Documents.Inline r = span.Inlines.Count == 1 && span.Inlines.FirstInline is Run only ? Detach(span, only) : span;
                if (t.Link is { } url)
                {
                    var h = new Hyperlink(r) { ToolTip = url + "\n(Ctrl + tıkla)", Tag = url, Foreground = dark ? Ui.Brush("InfoBrush") : Fill("#1D4ED8") };
                    h.Click += (_, _) => Ui.OpenLink(url);
                    r = h;
                }
                r.FontFamily = Family(t.Font);
                r.FontSize = Math.Max(1, t.Size * Px * (t.Superscript || t.Subscript ? 0.7 : 1));
                if (t.Bold) r.FontWeight = FontWeights.Bold;
                if (t.Italic) r.FontStyle = FontStyles.Italic;
                var deco = new TextDecorationCollection();
                if (t.Underline) deco.Add(TextDecorations.Underline);
                if (t.Strike) deco.Add(TextDecorations.Strikethrough);
                if (deco.Count > 0) r.TextDecorations = deco;
                if (t.Color is { } c && t.Link is null && !(dark && c is "#000000")) r.Foreground = Fill(c);
                if (t.Highlight is { } hl) { r.Background = dark ? Ui.Brush("Hover") : Fill(hl); }
                if (t.Superscript) r.BaselineAlignment = BaselineAlignment.Superscript;
                if (t.Subscript) r.BaselineAlignment = BaselineAlignment.Subscript;
                return r;
            case ImageRun img:
                try
                {
                    var bmp = Decode(img.Data);
                    double w = img.Width > 0 ? img.Width * Px : bmp.Width, h = img.Height > 0 ? img.Height * Px : bmp.Height;
                    return Hold(new Image { Source = bmp, Width = Math.Max(4, w), Height = Math.Max(4, h), Stretch = Stretch.Fill }, img);
                }
                catch (Exception e) when (e is NotSupportedException or FileFormatException or IOException or ArgumentException) { return Hold(Chip("[Görsel]"), img); }
            case PageBreakRun:
                return Hold(new Border { Width = 420, Height = 18, Child = new TextBlock { Text = "— sayfa sonu —", Foreground = Brushes.Gray, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center } }, i);
            case ObjectRun o: return Hold(Chip(o.Label), o);
            default: return new Run();
        }
    }

    private static Run Detach(Span parent, Run r) { parent.Inlines.Remove(r); return r; }
    private static InlineUIContainer Hold(UIElement e, Inline i) => new(e) { Tag = new Token(i), BaselineAlignment = BaselineAlignment.Bottom };
    public static void Retag(InlineUIContainer c, Inline i) => c.Tag = new Token(i);
    private static Border Chip(string text) => new() { Background = Fill("#E5E7EB"), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Child = new TextBlock { Text = text, Foreground = Fill("#4B5563"), FontSize = 12 } };

    public static BitmapSource Decode(byte[] data)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 0;
        image.StreamSource = new MemoryStream(data);
        image.EndInit();
        image.Freeze();
        return image;
    }

    public static InlineUIContainer NewImage(byte[] data, double maxWidth)
    {
        var bmp = Decode(data);
        var k = Math.Min(1, maxWidth / bmp.Width);
        return Hold(new Image { Source = bmp, Width = bmp.Width * k, Height = bmp.Height * k }, new ImageRun(data, bmp.Width * k / Px, bmp.Height * k / Px));
    }

    private static SolidColorBrush Fill(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private static Table BuildTable(TableBlock t, bool dark)
    {
        var table = new Table { CellSpacing = 0, Tag = t.SourceId, Margin = new Thickness(0, 4, 0, 10) };
        var columns = Math.Max(1, t.Rows.Select(r => r.Cells.Sum(c => c.ColumnSpan)).DefaultIfEmpty(1).Max());
        for (var i = 0; i < columns; i++)
            table.Columns.Add(new TableColumn { Width = i < t.ColumnWidths.Count && t.ColumnWidths[i] > 1 ? new GridLength(t.ColumnWidths[i] * Px) : new GridLength(1, GridUnitType.Star) });
        var group = new TableRowGroup();
        table.RowGroups.Add(group);
        var line = dark ? Ui.Brush("LineStrong") : Fill(t.BorderColor);
        foreach (var r in t.Rows)
        {
            var row = new System.Windows.Documents.TableRow();
            foreach (var c in r.Cells)
            {
                // Vertically merged cells stay separate on screen so that every cell keeps its place when saving.
                var cell = new System.Windows.Documents.TableCell { ColumnSpan = c.ColumnSpan, Padding = new Thickness(6, 3, 6, 3), Tag = c.ContinuesAbove ? "merge" : null };
                if (t.Borders) { cell.BorderBrush = line; cell.BorderThickness = new Thickness(0.5, c.ContinuesAbove ? 0 : 0.5, 0.5, 0.5); }
                if (c.Fill is { } f) cell.Background = dark ? Ui.Brush("Raised") : Fill(f);
                AddBlocks(c.Blocks, cell.Blocks, dark);
                if (cell.Blocks.Count == 0) cell.Blocks.Add(new Paragraph());
                row.Cells.Add(cell);
            }
            group.Rows.Add(row);
        }
        return table;
    }

    // ---- screen → model -------------------------------------------------------------------------------------------

    public static RichDocument Read(FlowDocument flow, PageSetup page)
    {
        var doc = new RichDocument { Page = page };
        ReadBlocks(flow.Blocks, doc.Blocks, ListKind.None, 0);
        return doc;
    }

    private static void ReadBlocks(BlockCollection source, List<Block> target, ListKind kind, int level)
    {
        foreach (var b in source)
        {
            switch (b)
            {
                case Paragraph p: target.Add(ReadParagraph(p, kind, level)); kind = ListKind.None; break;
                case List l:
                    var k = l.MarkerStyle is TextMarkerStyle.Disc or TextMarkerStyle.Circle or TextMarkerStyle.Square or TextMarkerStyle.Box or TextMarkerStyle.None ? ListKind.Bullet : ListKind.Number;
                    var depth = Depth(l);
                    foreach (var item in l.ListItems) ReadBlocks(item.Blocks, target, k, depth);
                    break;
                case Table t:
                    var tb = new TableBlock { SourceId = t.Tag as string };
                    foreach (var r in t.RowGroups.SelectMany(g => g.Rows))
                    {
                        var row = new TableRow();
                        foreach (var c in r.Cells)
                        {
                            var cell = new TableCell { ColumnSpan = c.ColumnSpan, ContinuesAbove = c.Tag as string == "merge" };
                            ReadBlocks(c.Blocks, cell.Blocks, ListKind.None, 0);
                            row.Cells.Add(cell);
                        }
                        tb.Rows.Add(row);
                    }
                    target.Add(tb);
                    break;
                case Section s: ReadBlocks(s.Blocks, target, ListKind.None, 0); break;
                case BlockUIContainer { Child: Image { Source: BitmapSource bmp } }:
                    var image = new ParagraphBlock();
                    image.Inlines.Add(FromBitmap(bmp, bmp.Width, bmp.Height));
                    target.Add(image);
                    break;
            }
        }
    }

    private static int Depth(List l)
    {
        var d = 0;
        for (var p = l.Parent; p is not null; p = (p as FrameworkContentElement)?.Parent) if (p is List) d++;
        return d;
    }

    private static ParagraphBlock ReadParagraph(Paragraph p, ListKind kind, int level)
    {
        var b = new ParagraphBlock
        {
            SourceId = p.Tag as string, Heading = GetHeading(p), List = kind, ListLevel = level,
            Align = p.TextAlignment switch { TextAlignment.Center => TextAlign.Center, TextAlignment.Right => TextAlign.Right, TextAlignment.Justify => TextAlign.Justify, _ => TextAlign.Left }
        };
        foreach (var i in p.Inlines) ReadInline(i, b.Inlines, null);
        return b;
    }

    private static void ReadInline(System.Windows.Documents.Inline i, List<Inline> target, string? link)
    {
        switch (i)
        {
            case Run r: if (r.Text.Length > 0) target.Add(Format(r, r.Text, link)); break;
            case LineBreak: target.Add(Format(i, "\n", link)); break;
            case InlineUIContainer { Tag: Token t }: target.Add(t.Inline); break;
            case InlineUIContainer { Child: Image { Source: BitmapSource bmp } img }: target.Add(FromBitmap(bmp, double.IsNaN(img.Width) ? bmp.Width : img.Width, double.IsNaN(img.Height) ? bmp.Height : img.Height)); break;
            case Hyperlink h: foreach (var x in h.Inlines) ReadInline(x, target, h.Tag as string ?? h.NavigateUri?.OriginalString); break;
            case Span s: foreach (var x in s.Inlines) ReadInline(x, target, link); break;
        }
    }

    private static ImageRun FromBitmap(BitmapSource bmp, double w, double h)
    {
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
        using var ms = new MemoryStream();
        png.Save(ms);
        return new ImageRun(ms.ToArray(), w / Px, h / Px);
    }

    private static TextRun Format(System.Windows.Documents.Inline e, string text, string? link)
    {
        var baseline = Script(e);
        var decorations = Decorations(e);
        return new TextRun(text)
        {
            Font = e.FontFamily.Source.Split(',')[0].Trim(),
            Size = Math.Round(e.FontSize / Px / (baseline != 0 ? 0.7 : 1) * 2) / 2,
            Bold = e.FontWeight.ToOpenTypeWeight() >= 600, Italic = e.FontStyle != FontStyles.Normal,
            Underline = decorations.Any(d => d.Location == TextDecorationLocation.Underline) && link is null, Strike = decorations.Any(d => d.Location == TextDecorationLocation.Strikethrough),
            Color = link is null && e.Foreground is SolidColorBrush f && f.Color != Colors.Black ? Hex(f.Color) : null, Highlight = Background(e),
            Superscript = baseline > 0, Subscript = baseline < 0, Link = link
        };
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    // These properties are not inherited by WPF, so the surrounding spans are checked as well.
    private static IEnumerable<System.Windows.Documents.Inline> Up(System.Windows.Documents.Inline e)
    {
        for (DependencyObject? x = e; x is System.Windows.Documents.Inline i; x = i.Parent) yield return i;
    }
    private static List<TextDecoration> Decorations(System.Windows.Documents.Inline e) => Up(e).Where(i => i is not Hyperlink && i.TextDecorations is not null).SelectMany(i => i.TextDecorations).ToList();
    private static string? Background(System.Windows.Documents.Inline e) => Up(e).Select(i => i.Background as SolidColorBrush).FirstOrDefault(b => b is { Color.A: > 0 }) is { } b ? Hex(b.Color) : null;
    private static int Script(System.Windows.Documents.Inline e) => Up(e).Select(i => i.BaselineAlignment switch { BaselineAlignment.Superscript => 1, BaselineAlignment.Subscript => -1, _ => 0 }).FirstOrDefault(v => v != 0);

    /// <summary>Read-only, selectable viewer in the dark theme; used for Markdown previews and summaries.</summary>
    public static FlowDocumentScrollViewer Reader(RichDocument doc)
    {
        var flow = Build(doc, dark: true);
        flow.PagePadding = new Thickness(4);
        flow.FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        foreach (var b in flow.Blocks) UseUiFont(b);
        return new FlowDocumentScrollViewer { Document = flow, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsToolBarVisible = false, IsSelectionEnabled = true, Focusable = true, SelectionBrush = Ui.Brush("Accent") };
    }

    private static void UseUiFont(DependencyObject o)
    {
        if (o is TextElement e && !e.FontFamily.Source.StartsWith("Consolas")) e.ClearValue(TextElement.FontFamilyProperty);
        foreach (var child in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>()) UseUiFont(child);
    }
}

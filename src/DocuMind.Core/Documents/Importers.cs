using DocuMind.Core.Common;
using HtmlAgilityPack;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace DocuMind.Core.Documents;

/// <summary>Plain text, Markdown and HTML into the common document model.</summary>
public static class Importers
{
    public static RichDocument FromPlainText(string text, bool monospace = false)
    {
        var doc = new RichDocument();
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var p = ParagraphBlock.Of(line, monospace ? 9.5 : 11, font: monospace ? "Consolas" : "Calibri");
            p.LineSpacing = 1.1;
            doc.Blocks.Add(p);
        }
        return doc;
    }

    // ---- Markdown -------------------------------------------------------------------------------------------------

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseTaskLists().UseEmphasisExtras().UseAutoLinks().Build();

    public static RichDocument FromMarkdown(string text, string? baseFolder = null)
    {
        var doc = new RichDocument();
        AddMarkdown(Markdown.Parse(text, Pipeline), doc.Blocks, 0, baseFolder);
        return doc;
    }

    private static readonly double[] HeadingSizes = [0, 22, 17, 14, 12.5, 11.5, 11];

    private static void AddMarkdown(IEnumerable<Markdig.Syntax.Block> blocks, List<Block> target, int depth, string? folder)
    {
        foreach (var b in blocks)
        {
            switch (b)
            {
                case HeadingBlock h:
                    var hp = new ParagraphBlock { Heading = h.Level, SpaceBefore = h.Level == 1 ? 6 : 12, SpaceAfter = 5, RuleBelow = h.Level <= 2 };
                    AddInlines(h.Inline, hp, new TextRun("") { Size = HeadingSizes[h.Level], Bold = true }, folder);
                    target.Add(hp);
                    break;
                case Markdig.Syntax.ParagraphBlock p:
                    var pp = new ParagraphBlock { SpaceAfter = 7, LineSpacing = 1.15, IndentLeft = depth * 18 };
                    AddInlines(p.Inline, pp, new TextRun(""), folder);
                    target.Add(pp);
                    break;
                case ListBlock l:
                    var n = int.TryParse(l.OrderedStart, out var s) ? s : 1;
                    foreach (var item in l.OfType<ListItemBlock>())
                    {
                        var inner = new List<Block>();
                        AddMarkdown(item, inner, 0, folder);
                        for (var i = 0; i < inner.Count; i++)
                        {
                            if (inner[i] is not ParagraphBlock ip) continue;
                            if (ip.List != ListKind.None) { ip.ListLevel++; ip.IndentLeft += 20; continue; }
                            ip.IndentLeft += 20;
                            ip.SpaceAfter = 3;
                            if (i > 0) continue;
                            ip.FirstLine = -16;
                            ip.List = l.IsOrdered ? ListKind.Number : ListKind.Bullet;
                            ip.ListNumber = n;
                            ip.ListLabel = l.IsOrdered ? $"{n}." : "•";
                        }
                        n++;
                        target.AddRange(inner);
                    }
                    break;
                case QuoteBlock q:
                    var quoted = new List<Block>();
                    AddMarkdown(q, quoted, depth + 1, folder);
                    foreach (var x in quoted.OfType<ParagraphBlock>()) x.Shading = "#F3F4F6";
                    target.AddRange(quoted);
                    break;
                case Markdig.Syntax.CodeBlock c:
                    var code = ParagraphBlock.Of(c.Lines.ToString().TrimEnd(), 9.5, font: "Consolas");
                    code.Shading = "#F3F4F6";
                    code.SpaceAfter = 8;
                    target.Add(code);
                    break;
                case ThematicBreakBlock: target.Add(new ParagraphBlock { RuleBelow = true, SpaceAfter = 8 }); break;
                case Table t:
                    var tb = new TableBlock();
                    foreach (var r in t.OfType<Markdig.Extensions.Tables.TableRow>())
                    {
                        var row = new TableRow { IsHeader = r.IsHeader };
                        foreach (var c in r.OfType<Markdig.Extensions.Tables.TableCell>())
                        {
                            var cell = new TableCell { ColumnSpan = Math.Max(1, c.ColumnSpan), Fill = r.IsHeader ? "#E5E7EB" : null };
                            AddMarkdown(c, cell.Blocks, 0, folder);
                            foreach (var x in cell.Blocks.OfType<ParagraphBlock>())
                            {
                                x.SpaceAfter = 0;
                                if (r.IsHeader) for (var i = 0; i < x.Inlines.Count; i++) if (x.Inlines[i] is TextRun tr) x.Inlines[i] = tr with { Bold = true };
                            }
                            row.Cells.Add(cell);
                        }
                        tb.Rows.Add(row);
                    }
                    target.Add(tb);
                    break;
                case HtmlBlock html: target.AddRange(FromHtml(html.Lines.ToString()).Blocks); break;
                case ContainerBlock container: AddMarkdown(container, target, depth, folder); break;
            }
        }
    }

    private static void AddInlines(ContainerInline? container, ParagraphBlock p, TextRun f, string? folder)
    {
        for (var i = container?.FirstChild; i is not null; i = i.NextSibling)
        {
            switch (i)
            {
                case LiteralInline l: p.Inlines.Add(f with { Text = l.Content.ToString() }); break;
                case CodeInline c: p.Inlines.Add(f with { Text = c.Content, Font = "Consolas", Size = f.Size * 0.93, Highlight = "#EEF0F3" }); break;
                case LineBreakInline br: p.Inlines.Add(f with { Text = br.IsHard ? "\n" : " " }); break;
                case TaskList task: p.Inlines.Add(f with { Text = task.Checked ? "☑ " : "☐ " }); break;
                case AutolinkInline a: p.Inlines.Add(f with { Text = a.Url, Link = a.Url }); break;
                case LinkInline { IsImage: true } img:
                    if (folder is not null && LocalImage(folder, img.Url) is { } data) p.Inlines.Add(new ImageRun(data, 0, 0));
                    else p.Inlines.Add(f with { Text = $"[Görsel: {img.Url}]", Color = "#6B7280" });
                    break;
                case LinkInline link: AddInlines(link, p, f with { Link = link.Url }, folder); break;
                case EmphasisInline e:
                    AddInlines(e, p, e.DelimiterChar == '~' ? f with { Strike = true } : e.DelimiterCount >= 2 ? f with { Bold = true } : f with { Italic = true }, folder);
                    break;
                case HtmlInline h: if (h.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase)) p.Inlines.Add(f with { Text = "\n" }); break;
                case HtmlEntityInline ent: p.Inlines.Add(f with { Text = ent.Transcoded.ToString() }); break;
                case ContainerInline c: AddInlines(c, p, f, folder); break;
            }
        }
    }

    /// <summary>Only images that sit next to the document (or below it) are read; nothing is downloaded.</summary>
    private static byte[]? LocalImage(string folder, string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Contains(':') || url.StartsWith("//")) return null;
        try
        {
            var path = SafePaths.ResolveInside(folder, Uri.UnescapeDataString(url));
            return FileFormats.CategoryOf(path) == FileCategory.Image && new FileInfo(path) is { Exists: true, Length: < 30_000_000 } ? File.ReadAllBytes(path) : null;
        }
        catch (Exception e) when (e is DocuMindException or IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    // ---- HTML -----------------------------------------------------------------------------------------------------

    /// <summary>Structure and text only: scripts, style sheets and remote resources are ignored.</summary>
    public static RichDocument FromHtml(string html, string? baseFolder = null)
    {
        var parsed = new HtmlAgilityPack.HtmlDocument();
        parsed.LoadHtml(html);
        var doc = new RichDocument();
        new HtmlWalker(baseFolder).Walk(parsed.DocumentNode.SelectSingleNode("//body") ?? parsed.DocumentNode, doc.Blocks, new TextRun(""), new Context());
        doc.Blocks.RemoveAll(b => b is ParagraphBlock { RuleBelow: false } p && p.Inlines.Count == 0);
        return doc;
    }

    private sealed record Context(int ListLevel = -1, bool Ordered = false, bool Pre = false, TextAlign Align = TextAlign.Left, bool Quote = false);

    private sealed class HtmlWalker(string? folder)
    {
        private ParagraphBlock? _current;
        private readonly Dictionary<HtmlNode, int> _numbers = [];

        public void Walk(HtmlNode node, List<Block> target, TextRun f, Context c)
        {
            foreach (var n in node.ChildNodes)
            {
                if (n.NodeType == HtmlNodeType.Text) { AddText(HtmlEntity.DeEntitize(n.InnerText), target, f, c); continue; }
                if (n.NodeType != HtmlNodeType.Element) continue;
                var style = n.GetAttributeValue("style", "");
                var align = Align(n.GetAttributeValue("align", ""), style, c.Align);
                var ctx = c with { Align = align };
                switch (n.Name.ToLowerInvariant())
                {
                    case "script" or "style" or "head" or "noscript" or "template" or "svg" or "iframe" or "object": break;
                    case "br": Ensure(target, c).Inlines.Add(f with { Text = "\n" }); break;
                    case "hr": _current = null; target.Add(new ParagraphBlock { RuleBelow = true, SpaceAfter = 8 }); break;
                    case "b" or "strong" or "th": Walk(n, target, f with { Bold = true }, c); break;
                    case "i" or "em" or "cite": Walk(n, target, f with { Italic = true }, c); break;
                    case "u" or "ins": Walk(n, target, f with { Underline = true }, c); break;
                    case "s" or "del" or "strike": Walk(n, target, f with { Strike = true }, c); break;
                    case "sup": Walk(n, target, f with { Superscript = true }, c); break;
                    case "sub": Walk(n, target, f with { Subscript = true }, c); break;
                    case "code" or "kbd" or "samp": Walk(n, target, f with { Font = "Consolas" }, c); break;
                    case "a": Walk(n, target, f with { Link = n.GetAttributeValue("href", null!) is { Length: > 0 } href && !href.StartsWith('#') ? href : null }, c); break;
                    case "img":
                        if (folder is not null && LocalImage(folder, n.GetAttributeValue("src", "")) is { } data) Ensure(target, c).Inlines.Add(new ImageRun(data, 0, 0));
                        else if (n.GetAttributeValue("alt", "") is { Length: > 0 } alt) Ensure(target, c).Inlines.Add(f with { Text = $"[Görsel: {HtmlEntity.DeEntitize(alt)}]", Color = "#6B7280" });
                        break;
                    case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                        var level = n.Name[1] - '0';
                        _current = new ParagraphBlock { Heading = level, SpaceBefore = 10, SpaceAfter = 5, Align = align };
                        target.Add(_current);
                        Walk(n, target, f with { Bold = true, Size = HeadingSizes[level] }, ctx);
                        _current = null;
                        break;
                    case "ul" or "ol":
                        _current = null;
                        Walk(n, target, f, ctx with { ListLevel = c.ListLevel + 1, Ordered = n.Name == "ol" });
                        _current = null;
                        break;
                    case "li":
                        var lv = Math.Max(0, c.ListLevel);
                        var number = _numbers[n.ParentNode!] = _numbers.GetValueOrDefault(n.ParentNode!) + 1;
                        _current = new ParagraphBlock
                        {
                            List = c.Ordered ? ListKind.Number : ListKind.Bullet, ListLevel = lv, ListNumber = number, ListLabel = c.Ordered ? $"{number}." : "•",
                            IndentLeft = 20 * (lv + 1), FirstLine = -16, SpaceAfter = 3
                        };
                        target.Add(_current);
                        Walk(n, target, f, ctx);
                        _current = null;
                        break;
                    case "pre":
                        _current = new ParagraphBlock { Shading = "#F3F4F6", SpaceAfter = 8 };
                        target.Add(_current);
                        Walk(n, target, f with { Font = "Consolas", Size = 9.5 }, ctx with { Pre = true });
                        _current = null;
                        break;
                    case "table": _current = null; AddTable(n, target, f); _current = null; break;
                    case "p" or "div" or "section" or "article" or "header" or "footer" or "main" or "nav" or "aside" or "blockquote" or "form" or "figure"
                        or "figcaption" or "address" or "dl" or "dt" or "dd" or "body" or "html" or "fieldset" or "details" or "summary":
                        if (c.ListLevel < 0 || _current is { Inlines.Count: > 0 }) _current = null;
                        Walk(n, target, f, ctx with { Quote = c.Quote || n.Name == "blockquote" });
                        _current = null;
                        break;
                    default: Walk(n, target, f, c); break;
                }
            }
        }

        private static TextAlign Align(string attr, string style, TextAlign inherited)
        {
            var s = (attr + ";" + style).Replace(" ", "").ToLowerInvariant();
            return s.StartsWith("center") || s.Contains("text-align:center") ? TextAlign.Center
                : s.StartsWith("right") || s.Contains("text-align:right") ? TextAlign.Right
                : s.StartsWith("justify") || s.Contains("text-align:justify") ? TextAlign.Justify : inherited;
        }

        private ParagraphBlock Ensure(List<Block> target, Context c)
        {
            if (_current is not null) return _current;
            _current = new ParagraphBlock { SpaceAfter = 7, LineSpacing = 1.12, Align = c.Align, IndentLeft = c.Quote ? 18 : Math.Max(0, c.ListLevel + 1) * 20, Shading = c.Quote ? "#F3F4F6" : null };
            target.Add(_current);
            return _current;
        }

        private void AddText(string text, List<Block> target, TextRun f, Context c)
        {
            if (c.Pre) { Ensure(target, c).Inlines.Add(f with { Text = text.ReplaceLineEndings("\n") }); return; }
            var collapsed = string.Join(' ', text.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));
            if (collapsed.Length == 0)
            {
                if (text.Length > 0 && _current is { Inlines.Count: > 0 }) _current.Inlines.Add(f with { Text = " " });
                return;
            }
            if (char.IsWhiteSpace(text[0]) && _current is { Inlines.Count: > 0 }) collapsed = " " + collapsed;
            if (char.IsWhiteSpace(text[^1])) collapsed += " ";
            Ensure(target, c).Inlines.Add(f with { Text = collapsed });
        }

        private void AddTable(HtmlNode table, List<Block> target, TextRun f)
        {
            var tb = new TableBlock();
            foreach (var tr in table.Descendants("tr").Where(r => r.Ancestors("table").First() == table))
            {
                var row = new TableRow();
                foreach (var td in tr.ChildNodes.Where(x => x.Name is "td" or "th"))
                {
                    var cell = new TableCell { ColumnSpan = Math.Clamp(td.GetAttributeValue("colspan", 1), 1, 50), Fill = td.Name == "th" ? "#E5E7EB" : null };
                    _current = null;
                    Walk(td, cell.Blocks, td.Name == "th" ? f with { Bold = true } : f, new Context());
                    foreach (var p in cell.Blocks.OfType<ParagraphBlock>()) p.SpaceAfter = 0;
                    row.Cells.Add(cell);
                }
                if (row.Cells.Count > 0) tb.Rows.Add(row);
            }
            if (tb.Rows.Count > 0) target.Add(tb);
        }
    }
}

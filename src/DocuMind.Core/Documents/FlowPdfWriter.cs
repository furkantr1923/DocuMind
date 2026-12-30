using System.Globalization;
using DocuMind.Core.Common;
using SkiaSharp;

namespace DocuMind.Core.Documents;

/// <summary>
/// Lays a <see cref="RichDocument"/> out on pages and writes a PDF with real, selectable text. Supports wrapping,
/// justification, lists, tables across pages, images, headers and footers. It is a compact engine, not a Word clone:
/// floating objects, columns and charts are out of its scope.
/// </summary>
public static class FlowPdfWriter
{
    public static void Write(RichDocument doc, string destination, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var page = doc.Page;
        var header = new Layouter(page.ContentWidth).Flow(doc.Header);
        var footer = new Layouter(page.ContentWidth).Flow(doc.Footer);
        var headerHeight = header.Sum(b => b.Height);
        var footerHeight = footer.Sum(b => b.Height);
        var top = Math.Max(page.Top, header.Count == 0 ? 0 : page.HeaderDistance + headerHeight + 6);
        var bottom = Math.Max(page.Bottom, footer.Count == 0 ? 0 : page.FooterDistance + footerHeight + 6);
        var available = Math.Max(72, page.Height - top - bottom);

        var pages = Paginate(new Layouter(page.ContentWidth, available).Flow(doc.Blocks), available, ct);

        SafePaths.WriteAtomically(destination, temp => { Draft(temp); Pdf.FontSubsetter.Shrink(temp); });

        void Draft(string temp)
        {
            using var stream = new SKFileWStream(temp);
            using var pdf = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata
            {
                Creator = "DocuMind", Producer = "DocuMind", RasterDpi = 200, EncodingQuality = 90, Creation = DateTime.Now
            }) ?? throw new DocuMindException("PDF oluşturulamadı.");
            for (var i = 0; i < pages.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var canvas = pdf.BeginPage((float)page.Width, (float)page.Height);
                var ctx = new DrawContext(canvas, i + 1, pages.Count);
                Draw(header, ctx, page.Left, page.HeaderDistance);
                Draw(pages[i], ctx, page.Left, top);
                Draw(footer, ctx, page.Left, page.Height - page.FooterDistance - footerHeight);
                pdf.EndPage();
                progress?.Report((i + 1.0) / pages.Count);
            }
            pdf.Close();
        }
    }

    private static void Draw(List<Box> boxes, DrawContext ctx, double x, double y)
    {
        foreach (var b in boxes)
        {
            b.Draw(ctx, x, y);
            y += b.Height;
        }
    }

    private static List<List<Box>> Paginate(List<Box> boxes, double available, CancellationToken ct)
    {
        var pages = new List<List<Box>> { new() };
        double y = 0;
        var queue = new LinkedList<Box>(boxes);
        while (queue.First is { } node)
        {
            ct.ThrowIfCancellationRequested();
            var box = node.Value;
            queue.RemoveFirst();
            var current = pages[^1];
            if (box.PageBreak)
            {
                if (current.Count > 0) { pages.Add([]); y = 0; }
                if (box.Height <= 0) continue;
                current = pages[^1];
            }
            var needed = box.Height;
            // Keep a heading together with the first line that follows it.
            for (var n = queue.First; box.KeepWithNext && n is not null && needed < available / 2; n = n.Next)
            {
                needed += n.Value.Height;
                if (!n.Value.KeepWithNext) break;
            }
            if (y + needed > available + 0.5)
            {
                if (y + box.Height > available + 0.5 && box.Split(available - y) is { } parts)
                {
                    current.Add(parts.First);
                    queue.AddFirst(parts.Remaining);
                    pages.Add([]);
                    y = 0;
                    continue;
                }
                if (current.Count > 0)
                {
                    pages.Add([]);
                    y = 0;
                    queue.AddFirst(box.WithoutBreak());
                    continue;
                }
            }
            current.Add(box);
            y += box.Height;
        }
        if (pages.Count > 1 && pages[^1].Count == 0) pages.RemoveAt(pages.Count - 1);
        return pages;
    }

    // ---- boxes ----------------------------------------------------------------------------------------------------

    private sealed record DrawContext(SKCanvas Canvas, int Page, int Pages);

    private abstract class Box
    {
        public double Height { get; set; }
        public bool PageBreak { get; set; }
        public bool KeepWithNext { get; init; }
        public abstract void Draw(DrawContext c, double x, double y);
        /// <summary>Splits so that the first part fits; null when the box is indivisible or nothing fits.</summary>
        public virtual (Box First, Box Remaining)? Split(double height) => null;
        public Box WithoutBreak() { PageBreak = false; return this; }
    }

    private sealed class BreakBox : Box
    {
        public BreakBox() => PageBreak = true;
        public override void Draw(DrawContext c, double x, double y) { }
    }

    private sealed record Piece(string Text, TextRun Format, SKFont Font, double X, double Width, SKImage? Image = null, double ImageHeight = 0, bool Dots = false);

    private sealed class LineBox : Box
    {
        public required List<Piece> Pieces { get; init; }
        public double SpaceBefore { get; init; }
        public double Baseline { get; init; }
        public double LineHeight { get; init; }
        public string? Shading { get; init; }
        public double ShadeX { get; init; }
        public double ShadeWidth { get; init; }
        public bool Rule { get; init; }

        public override void Draw(DrawContext c, double x, double y)
        {
            y += SpaceBefore;
            using var paint = new SKPaint { IsAntialias = true };
            if (Shading is { } s)
            {
                paint.Color = SKColor.Parse(s);
                c.Canvas.DrawRect((float)(x + ShadeX), (float)y - 0.3f, (float)ShadeWidth, (float)LineHeight + 0.6f, paint);
            }
            foreach (var p in Pieces)
            {
                var px = (float)(x + p.X);
                var by = (float)(y + Baseline);
                if (p.Image is { } image)
                {
                    c.Canvas.DrawImage(image, new SKRect(px, (float)(by - p.ImageHeight), (float)(px + p.Width), by),
                        new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
                    continue;
                }
                var text = p.Format.Field switch
                {
                    "PAGE" => c.Page.ToString(CultureInfo.InvariantCulture),
                    "NUMPAGES" => c.Pages.ToString(CultureInfo.InvariantCulture),
                    _ => p.Text
                };
                if (p.Format.Highlight is { } h)
                {
                    paint.Color = SKColor.Parse(h);
                    c.Canvas.DrawRect(px, by - p.Font.Size * 0.95f, (float)p.Width, p.Font.Size * 1.2f, paint);
                }
                paint.Color = p.Format.Color is { } col ? SKColor.Parse(col) : p.Format.Link is not null ? new SKColor(0x1D, 0x4E, 0xD8) : SKColors.Black;
                var dy = p.Format.Superscript ? -p.Font.Size * 0.45f : p.Format.Subscript ? p.Font.Size * 0.2f : 0;
                if (p.Dots) { DrawDots(c.Canvas, p, px, by, paint); continue; }
                if (text.Length > 0) c.Canvas.DrawText(text, px, by + dy, SKTextAlign.Left, p.Font, paint);
                paint.StrokeWidth = Math.Max(0.5f, p.Font.Size / 18);
                if (p.Format.Underline || p.Format.Link is not null) c.Canvas.DrawLine(px, by + p.Font.Size * 0.12f, (float)(px + p.Width), by + p.Font.Size * 0.12f, paint);
                if (p.Format.Strike) c.Canvas.DrawLine(px, by - p.Font.Size * 0.28f, (float)(px + p.Width), by - p.Font.Size * 0.28f, paint);
            }
            if (Rule)
            {
                paint.Color = new SKColor(0x9A, 0xA0, 0xA6);
                paint.StrokeWidth = 0.7f;
                c.Canvas.DrawLine((float)(x + ShadeX), (float)(y + LineHeight + 1), (float)(x + ShadeX + ShadeWidth), (float)(y + LineHeight + 1), paint);
            }
        }

        private static void DrawDots(SKCanvas canvas, Piece p, float x, float y, SKPaint paint)
        {
            var w = p.Font.MeasureText(".") * 1.6f;
            if (w <= 0) return;
            for (var dx = x + w; dx < x + p.Width - w; dx += w) canvas.DrawText(".", dx, y, SKTextAlign.Left, p.Font, paint);
        }
    }

    private sealed class RowBox : Box
    {
        public const double PadX = 5, PadY = 3;
        public required List<(double X, double Width, string? Fill, bool TopLine, bool BottomLine, List<Box> Content)> Cells { get; init; }
        public bool Borders { get; init; }
        public string BorderColor { get; init; } = "#9AA0A6";

        public override void Draw(DrawContext c, double x, double y)
        {
            using var paint = new SKPaint { IsAntialias = true };
            foreach (var cell in Cells)
            {
                float l = (float)(x + cell.X), t = (float)y, r = (float)(x + cell.X + cell.Width), b = (float)(y + Height);
                if (cell.Fill is { } f)
                {
                    paint.Color = SKColor.Parse(f);
                    c.Canvas.DrawRect(new SKRect(l, t, r, b), paint);
                }
                if (Borders)
                {
                    paint.Color = SKColor.Parse(BorderColor);
                    paint.StrokeWidth = 0.6f;
                    if (cell.TopLine) c.Canvas.DrawLine(l, t, r, t, paint);
                    if (cell.BottomLine) c.Canvas.DrawLine(l, b, r, b, paint);
                    c.Canvas.DrawLine(l, t, l, b, paint);
                    c.Canvas.DrawLine(r, t, r, b, paint);
                }
                var cy = y + PadY;
                foreach (var box in cell.Content)
                {
                    box.Draw(c, x + cell.X + PadX, cy);
                    cy += box.Height;
                }
            }
        }

        public override (Box, Box)? Split(double height)
        {
            var room = height - 2 * PadY;
            if (room < 14) return null;
            var first = new List<(double, double, string?, bool, bool, List<Box>)>();
            var rest = new List<(double, double, string?, bool, bool, List<Box>)>();
            var any = false;
            foreach (var cell in Cells)
            {
                double used = 0;
                var n = 0;
                while (n < cell.Content.Count && used + cell.Content[n].Height <= room) used += cell.Content[n++].Height;
                any |= n > 0;
                first.Add((cell.X, cell.Width, cell.Fill, cell.TopLine, true, cell.Content.Take(n).ToList()));
                rest.Add((cell.X, cell.Width, cell.Fill, true, cell.BottomLine, cell.Content.Skip(n).ToList()));
            }
            if (!any || rest.All(r => r.Item6.Count == 0)) return null;
            return (Make(first), Make(rest));

            RowBox Make(List<(double, double, string?, bool, bool, List<Box>)> cells) => new()
            {
                Cells = cells, Borders = Borders, BorderColor = BorderColor,
                Height = cells.Max(c => c.Item6.Sum(b => b.Height)) + 2 * PadY
            };
        }
    }

    // ---- layout ---------------------------------------------------------------------------------------------------

    private sealed class Layouter(double width, double pageHeight = 10000)
    {
        public List<Box> Flow(IEnumerable<Block> blocks)
        {
            var boxes = new List<Box>();
            foreach (var b in blocks)
            {
                if (b is ParagraphBlock p) Paragraph(p, boxes);
                else if (b is TableBlock t) Table(t, boxes);
            }
            return boxes;
        }

        private void Paragraph(ParagraphBlock p, List<Box> boxes)
        {
            if (p.PageBreakBefore) boxes.Add(new BreakBox());
            // A page break in the middle of a paragraph splits it into parts.
            var parts = new List<List<Inline>> { new() };
            foreach (var i in p.Inlines)
            {
                if (i is PageBreakRun) parts.Add([]);
                else parts[^1].Add(i);
            }
            for (var n = 0; n < parts.Count; n++)
            {
                if (n > 0) boxes.Add(new BreakBox());
                if (parts.Count > 1 && parts[n].Count == 0) continue;
                Lines(p, parts[n], boxes, first: n == 0, last: n == parts.Count - 1);
            }
        }

        private void Lines(ParagraphBlock p, List<Inline> inlines, List<Box> boxes, bool first, bool last)
        {
            var left = Math.Min(p.IndentLeft, width * 0.6);
            var right = Math.Min(p.IndentRight, width * 0.3);
            var lineWidth = Math.Max(36, width - left - right);
            var size = inlines.OfType<TextRun>().FirstOrDefault()?.Size ?? 11;
            var tokens = Tokenize(inlines);

            var line = new List<Piece>();
            double x = first ? p.FirstLine : 0;
            if (first && p.ListLabel is { } label)
            {
                var format = inlines.OfType<TextRun>().FirstOrDefault() ?? new TextRun("") { Size = size };
                format = format with { Text = label, Underline = false, Strike = false, Link = null, Highlight = null, Superscript = false, Subscript = false };
                var font = FontFor(format);
                if (p.FirstLine >= 0) x = -Math.Max(18, font.MeasureText(label) + 6);
                line.Add(new Piece(label, format, font, x, font.MeasureText(label)));
                x = Math.Max(0, x + font.MeasureText(label) + 4);
            }
            var start = line.Count;
            var produced = new List<(List<Piece> Pieces, int Start, bool Hard)>();

            void Close(bool hard)
            {
                produced.Add((line, start, hard));
                line = [];
                start = 0;
                x = 0;
            }

            foreach (var tok in tokens)
            {
                if (tok.Text == "\n") { Close(true); continue; }
                if (tok.Text == "\t" && tok.Image is null)
                {
                    var stop = p.Tabs.FirstOrDefault(s => s.Position - left > x + 0.5);
                    if (stop is { Align: TextAlign.Right or TextAlign.Center })
                    {
                        // Width of what follows up to the next tab or line end.
                        var following = tokens.SkipWhile(t => !ReferenceEquals(t, tok)).Skip(1).TakeWhile(t => t.Text is not ("\t" or "\n")).Sum(t => t.Width);
                        var target = Math.Min(stop.Position - left, lineWidth) - (stop.Align == TextAlign.Right ? following : following / 2);
                        if (target > x) line.Add(tok with { Text = "", X = x, Width = target - x, Dots = stop.Dots });
                        x = Math.Max(x, target);
                    }
                    else
                    {
                        var next = stop is not null ? stop.Position - left : (Math.Floor(x / 36 + 0.02) + 1) * 36;
                        if (stop is { Dots: true }) line.Add(tok with { Text = "", X = x, Width = next - x, Dots = true });
                        x = next;
                    }
                    continue;
                }
                var isSpace = tok.Image is null && tok.Text == " ";
                if (x + tok.Width > lineWidth + 0.3 && !isSpace && line.Count > start) Close(false);
                if (isSpace && line.Count == start && produced.Count > 0) continue; // no space at the start of a wrapped line
                if (tok.Image is null && tok.Width > lineWidth) // a word longer than the line: break by characters
                {
                    foreach (var part in BreakWord(tok, lineWidth))
                    {
                        if (x + part.Width > lineWidth && line.Count > start) Close(false);
                        line.Add(part with { X = x });
                        x += part.Width;
                    }
                    continue;
                }
                var piece = tok;
                if (tok.Image is not null)
                {
                    var k = Math.Min(1, Math.Min(lineWidth / tok.Width, pageHeight * 0.95 / tok.ImageHeight));
                    piece = tok with { Width = tok.Width * k, ImageHeight = tok.ImageHeight * k };
                }
                line.Add(piece with { X = x });
                x += piece.Width;
            }
            if (line.Count > 0 || produced.Count == 0) Close(true);

            for (var i = 0; i < produced.Count; i++)
            {
                var (pieces, contentStart, hard) = produced[i];
                while (pieces.Count > contentStart && pieces[^1] is { Text: " ", Image: null }) pieces.RemoveAt(pieces.Count - 1);
                double used = pieces.Count > contentStart ? pieces[^1].X + pieces[^1].Width : 0;
                var free = lineWidth - used;
                double shift = left + p.Align switch { TextAlign.Center => free / 2, TextAlign.Right => free, _ => 0 };
                var gaps = pieces.Skip(contentStart).Count(s => s is { Text: " ", Image: null });
                var extra = p.Align == TextAlign.Justify && !hard && gaps > 0 && free > 0 && free < lineWidth * 0.4 ? free / gaps : 0;
                double carry = 0;
                var placed = new List<Piece>(pieces.Count);
                for (var k = 0; k < pieces.Count; k++)
                {
                    var piece = pieces[k];
                    var isGap = k >= contentStart && piece is { Text: " ", Image: null };
                    placed.Add(piece with { X = piece.X + shift + carry, Width = piece.Width + (isGap ? extra : 0) });
                    if (isGap) carry += extra;
                }

                double ascent = size * 0.93, descent = size * 0.24;
                foreach (var piece in pieces)
                {
                    if (piece.Image is not null) { ascent = Math.Max(ascent, piece.ImageHeight); continue; }
                    var m = piece.Font.Metrics;
                    ascent = Math.Max(ascent, -m.Ascent);
                    descent = Math.Max(descent, m.Descent + m.Leading);
                }
                var hasImage = pieces.Any(z => z.Image is not null);
                var natural = ascent + descent;
                var height = hasImage ? natural : natural * Math.Clamp(p.LineSpacing, 0.7, 4);
                var before = first && i == 0 ? p.SpaceBefore : 0;
                var after = last && i == produced.Count - 1 ? p.SpaceAfter : 0;
                boxes.Add(new LineBox
                {
                    Pieces = Join(placed), Baseline = ascent + (height - natural) * 0.5, LineHeight = height, SpaceBefore = before,
                    Height = before + height + after, KeepWithNext = p.KeepWithNext || p.Heading > 0,
                    Shading = p.Shading, ShadeX = left, ShadeWidth = lineWidth, Rule = p.RuleBelow && after >= 0 && i == produced.Count - 1
                });
            }
        }

        /// <summary>Joins neighbouring words of the same run, so the PDF contains phrases instead of single words.</summary>
        private static List<Piece> Join(List<Piece> pieces)
        {
            var result = new List<Piece>();
            foreach (var p in pieces)
            {
                if (result.Count > 0 && result[^1] is { Image: null, Dots: false } last && p is { Image: null, Dots: false } && last.Format.Field is null
                    && ReferenceEquals(last.Font, p.Font) && last.Format.SameFormat(p.Format) && Math.Abs(last.X + last.Width - p.X) < 0.05
                    && Math.Abs(last.Font.MeasureText(last.Text + p.Text) - (last.Width + p.Width)) < 0.2)
                    result[^1] = last with { Text = last.Text + p.Text, Width = last.Width + p.Width };
                else result.Add(p);
            }
            return result;
        }

        private static IEnumerable<Piece> BreakWord(Piece word, double max)
        {
            var from = 0;
            while (from < word.Text.Length)
            {
                var n = Math.Max(1, word.Font.BreakText(word.Text.AsSpan(from), (float)max));
                var part = word.Text.Substring(from, Math.Min(n, word.Text.Length - from));
                yield return word with { Text = part, Width = word.Font.MeasureText(part) };
                from += part.Length;
            }
        }

        private readonly Dictionary<(string, double, bool, bool, IntPtr), SKFont> _fonts = [];

        private SKFont FontFor(TextRun r, SKTypeface? typeface = null)
        {
            var size = r.Superscript || r.Subscript ? r.Size * 0.65 : r.Size;
            size = Math.Clamp(size, 1, 400);
            typeface ??= Fonts.Get(r.Font, r.Bold, r.Italic);
            var key = (r.Font, size, r.Bold, r.Italic, typeface.Handle);
            if (!_fonts.TryGetValue(key, out var f)) _fonts[key] = f = new SKFont(typeface, (float)size) { Subpixel = true };
            return f;
        }

        private List<Piece> Tokenize(List<Inline> inlines)
        {
            var tokens = new List<Piece>();
            foreach (var inline in inlines)
            {
                if (inline is ImageRun img)
                {
                    var image = SKImage.FromEncodedData(img.Data);
                    var fmt = new TextRun("");
                    if (image is null) { Words(new TextRun("[Görsel]") { Color = "#6B7280" }, tokens); continue; }
                    double w = img.Width > 0 ? img.Width : image.Width * 0.75, h = img.Height > 0 ? img.Height : image.Height * 0.75;
                    tokens.Add(new Piece("", fmt, FontFor(fmt), 0, w, image, h));
                }
                else if (inline is ObjectRun o) Words(new TextRun(o.Label) { Color = "#6B7280" }, tokens);
                else if (inline is TextRun t) Words(t, tokens);
            }
            return tokens;
        }

        private void Words(TextRun t, List<Piece> tokens)
        {
            var font = FontFor(t);
            var text = t.Text;
            var i = 0;
            while (i < text.Length)
            {
                if (text[i] is ' ' or '\n' or '\t')
                {
                    var s = text[i].ToString();
                    tokens.Add(new Piece(s, t, font, 0, s == " " ? font.MeasureText(" ") : 0));
                    i++;
                    continue;
                }
                var j = i;
                while (j < text.Length && text[j] is not (' ' or '\n' or '\t')) j++;
                AddWord(text[i..j], t, font, tokens);
                i = j;
            }
        }

        /// <summary>Switches to a fallback typeface for characters the chosen font does not contain.</summary>
        private void AddWord(string word, TextRun t, SKFont font, List<Piece> tokens)
        {
            if (font.ContainsGlyphs(word)) { tokens.Add(new Piece(word, t, font, 0, font.MeasureText(word))); return; }
            var i = 0;
            while (i < word.Length)
            {
                var len = char.IsSurrogatePair(word, i) ? 2 : 1;
                var use = Pick(word.Substring(i, len));
                var j = i + len;
                while (j < word.Length)
                {
                    var l = char.IsSurrogatePair(word, j) ? 2 : 1;
                    if (!ReferenceEquals(Pick(word.Substring(j, l)), use)) break;
                    j += l;
                }
                var part = word[i..j];
                tokens.Add(new Piece(part, t, use, 0, use.MeasureText(part)));
                i = j;
            }

            SKFont Pick(string ch) => font.ContainsGlyphs(ch) ? font
                : Fonts.ForCharacter(char.ConvertToUtf32(ch, 0)) is { } f ? FontFor(t, f) : font;
        }

        // ---- tables ----

        private void Table(TableBlock t, List<Box> boxes)
        {
            var columns = Math.Max(1, t.Rows.Select(r => r.Cells.Sum(c => c.ColumnSpan)).DefaultIfEmpty(0).Max());
            var widths = Enumerable.Range(0, columns).Select(i => i < t.ColumnWidths.Count && t.ColumnWidths[i] > 1 ? t.ColumnWidths[i] : 0).ToArray();
            if (widths.Any(w => w <= 0)) widths = NaturalWidths(t, columns);
            var total = widths.Sum();
            if (total > width) for (var i = 0; i < columns; i++) widths[i] *= width / total;

            for (var r = 0; r < t.Rows.Count; r++)
            {
                var row = t.Rows[r];
                var cells = new List<(double, double, string?, bool, bool, List<Box>)>();
                double x = 0;
                var col = 0;
                foreach (var c in row.Cells)
                {
                    var w = widths.Skip(col).Take(c.ColumnSpan).Sum();
                    var content = c.ContinuesAbove ? [] : new Layouter(Math.Max(12, w - 2 * RowBox.PadX), pageHeight).Flow(c.Blocks);
                    foreach (var box in content) box.PageBreak = false;
                    var below = r + 1 < t.Rows.Count && CellAt(t.Rows[r + 1], col) is { ContinuesAbove: true };
                    cells.Add((x, w, c.Fill, !c.ContinuesAbove, !below, content));
                    x += w;
                    col += c.ColumnSpan;
                }
                boxes.Add(new RowBox
                {
                    Cells = cells, Borders = t.Borders, BorderColor = t.BorderColor, KeepWithNext = row.IsHeader,
                    Height = Math.Max(row.MinHeight, cells.Select(c => c.Item6.Sum(b => b.Height)).DefaultIfEmpty(0).Max() + 2 * RowBox.PadY)
                });
            }
            boxes.Add(new LineBox { Pieces = [], Height = 6 });
        }

        private static TableCell? CellAt(TableRow row, int column)
        {
            var c = 0;
            foreach (var cell in row.Cells)
            {
                if (c == column) return cell;
                c += cell.ColumnSpan;
            }
            return null;
        }

        private double[] NaturalWidths(TableBlock t, int columns)
        {
            var w = new double[columns];
            foreach (var row in t.Rows.Take(200))
            {
                var col = 0;
                foreach (var c in row.Cells)
                {
                    if (c.ColumnSpan == 1 && col < columns)
                    {
                        var longest = c.Blocks.OfType<ParagraphBlock>().Select(p => p.Inlines.OfType<TextRun>().Sum(r => (double)FontFor(r).MeasureText(r.Text))).DefaultIfEmpty(0).Max();
                        w[col] = Math.Max(w[col], Math.Min(longest + 2 * RowBox.PadX + 4, width * 0.6));
                    }
                    col += c.ColumnSpan;
                }
            }
            for (var i = 0; i < columns; i++) w[i] = Math.Max(w[i], 24);
            var sum = w.Sum();
            if (sum < width) for (var i = 0; i < columns; i++) w[i] *= width / sum;
            return w;
        }
    }
}

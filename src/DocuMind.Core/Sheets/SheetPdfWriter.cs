using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using SkiaSharp;

namespace DocuMind.Core.Sheets;

/// <summary>Prints every visible worksheet as a grid, scaled to the page width, with merged cells and colours.</summary>
public static class SheetPdfWriter
{
    private const double Margin = 34, MinScale = 0.45;

    public static void Write(SheetBook book, string destination, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var sheets = Enumerable.Range(0, book.SheetNames.Count).Where(s => !book.IsHidden(s) && book.RowCount(s) > 0 && book.ColumnCount(s) > 0).ToList();
        if (sheets.Count == 0) throw new DocuMindException("Çalışma kitabında yazdırılacak veri yok.");
        SafePaths.WriteAtomically(destination, temp => { Draft(temp); Pdf.FontSubsetter.Shrink(temp); });

        void Draft(string temp)
        {
            using var stream = new SKFileWStream(temp);
            using var pdf = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata { Creator = "DocuMind", Producer = "DocuMind", Creation = DateTime.Now })
                ?? throw new DocuMindException("PDF oluşturulamadı.");
            for (var i = 0; i < sheets.Count; i++)
            {
                WriteSheet(book, sheets[i], pdf, ct);
                progress?.Report((i + 1.0) / sheets.Count);
            }
            pdf.Close();
        }
    }

    private static void WriteSheet(SheetBook book, int sheet, SKDocument pdf, CancellationToken ct)
    {
        int rows = book.RowCount(sheet), cols = book.ColumnCount(sheet);
        while (cols > 1 && Enumerable.Range(0, rows).All(r => book.Display(sheet, r, cols - 1).Length == 0)) cols--;
        var widths = Enumerable.Range(0, cols).Select(c => book.ColumnHidden(sheet, c) ? 0 : book.ColumnWidth(sheet, c)).ToArray();
        var total = widths.Sum();

        var landscape = total > 595 - 2 * Margin;
        double pageW = landscape ? 842 : 595, pageH = landscape ? 595 : 842;
        double usableW = pageW - 2 * Margin, usableH = pageH - 2 * Margin - 18;

        // Very wide sheets continue on further pages instead of becoming unreadable.
        var scale = Math.Clamp(usableW / total, MinScale, 1);
        var bands = new List<(int From, int To)>();
        for (var from = 0; from < cols;)
        {
            var to = from;
            double w = 0;
            while (to < cols && (to == from || (w + widths[to]) * scale <= usableW + 0.5)) w += widths[to++];
            bands.Add((from, to));
            from = to;
        }

        var merges = book.Merges(sheet);
        var covered = new HashSet<(int, int)>();
        var starts = new Dictionary<(int, int), (int LastRow, int LastCol)>();
        foreach (var m in merges)
        {
            starts[(m.FirstRow, m.FirstColumn)] = (m.LastRow, m.LastColumn);
            for (var r = m.FirstRow; r <= Math.Min(m.LastRow, rows); r++)
                for (var c = m.FirstColumn; c <= Math.Min(m.LastColumn, cols); c++)
                    if (r != m.FirstRow || c != m.FirstColumn) covered.Add((r, c));
        }

        var fonts = new Dictionary<(string, double, bool, bool), SKFont>();
        SKFont FontOf(CellLook l)
        {
            var key = (l.Font, l.FontSize, l.Bold, l.Italic);
            return fonts.TryGetValue(key, out var f) ? f : fonts[key] = new SKFont(Fonts.Get(l.Font, l.Bold, l.Italic), (float)Math.Clamp(l.FontSize, 5, 48)) { Subpixel = true };
        }
        double HeightOf(int r) => Math.Min(book.RowHeight(sheet, r), usableH / scale);

        foreach (var (firstCol, lastCol) in bands)
            for (var row = 0; row < rows;)
            {
                ct.ThrowIfCancellationRequested();
                var end = row;
                double h = 0;
                while (end < rows && (end == row || (h + HeightOf(end)) * scale <= usableH)) h += HeightOf(end++);

                var canvas = pdf.BeginPage((float)pageW, (float)pageH);
                using var paint = new SKPaint { IsAntialias = true };
                using (var small = new SKFont(Fonts.Get("Calibri", false, false), 8.5f))
                {
                    paint.Color = new SKColor(0x6B, 0x72, 0x80);
                    canvas.DrawText(book.SheetNames[sheet], (float)Margin, (float)(Margin - 8), SKTextAlign.Left, small, paint);
                }
                canvas.Translate((float)Margin, (float)Margin);
                canvas.Scale((float)scale);
                double y = 0;
                for (var r = row; r < end; r++)
                {
                    double x = 0, rh = HeightOf(r);
                    for (var c = firstCol; c < lastCol; c++)
                    {
                        double w = widths[c], ch = rh;
                        if (w > 0 && rh > 0 && !covered.Contains((r, c)))
                        {
                            if (starts.TryGetValue((r, c), out var m))
                            {
                                w = Enumerable.Range(c, Math.Min(m.LastCol, lastCol - 1) - c + 1).Sum(k => widths[k]);
                                ch = Enumerable.Range(r, Math.Min(m.LastRow, end - 1) - r + 1).Sum(HeightOf);
                            }
                            DrawCell(canvas, paint, book, sheet, r, c, new SKRect((float)x, (float)y, (float)(x + w), (float)(y + ch)), FontOf,
                                overflow: !starts.ContainsKey((r, c)) ? Overflow(book, sheet, r, c, lastCol, widths) : 0);
                        }
                        x += widths[c];
                    }
                    y += rh;
                }
                pdf.EndPage();
                row = end;
            }
        foreach (var f in fonts.Values) f.Dispose();
    }

    /// <summary>Like Excel, long text may run over empty neighbours on the right.</summary>
    private static double Overflow(SheetBook book, int sheet, int r, int c, int lastCol, double[] widths)
    {
        double extra = 0;
        for (var k = c + 1; k < lastCol && book.Display(sheet, r, k).Length == 0 && book.Look(sheet, r, k).Fill is null; k++) extra += widths[k];
        return extra;
    }

    private static void DrawCell(SKCanvas canvas, SKPaint paint, SheetBook book, int sheet, int r, int c, SKRect box, Func<CellLook, SKFont> fontOf, double overflow)
    {
        var look = book.Look(sheet, r, c);
        if (look.Fill is { } fill)
        {
            paint.Style = SKPaintStyle.Fill;
            paint.Color = SKColor.Parse(fill);
            canvas.DrawRect(box, paint);
        }
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 0.4f;
        paint.Color = new SKColor(0xC4, 0xC9, 0xD0);
        canvas.DrawRect(box, paint);
        paint.Style = SKPaintStyle.Fill;

        var text = book.Display(sheet, r, c);
        if (text.Length == 0) return;
        var font = fontOf(look);
        paint.Color = look.Color is { } col ? SKColor.Parse(col) : SKColors.Black;
        const float pad = 2.5f;
        var inner = box.Width - 2 * pad;
        var number = book.IsNumber(sheet, r, c);
        var align = look.Align ?? (number ? TextAlign.Right : TextAlign.Left);
        var lines = Wrap(text, font, inner, look.Wrap);
        if (number && lines.Count == 1 && font.MeasureText(lines[0]) > inner + 1) lines = [new string('#', Math.Max(1, (int)(inner / font.MeasureText("#"))))];

        canvas.Save();
        var clip = box;
        if (!look.Wrap && align == TextAlign.Left) clip.Right += (float)overflow;
        canvas.ClipRect(clip);
        var lh = font.Spacing;
        var y = lines.Count * lh <= box.Height ? box.Bottom - (lines.Count - 1) * lh - font.Metrics.Descent - 1 : box.Top - font.Metrics.Ascent;
        foreach (var line in lines)
        {
            var (x, a) = align switch
            {
                TextAlign.Right => (box.Right - pad, SKTextAlign.Right),
                TextAlign.Center => (box.MidX, SKTextAlign.Center),
                _ => (box.Left + pad, SKTextAlign.Left)
            };
            canvas.DrawText(line, x, y, a, font, paint);
            y += lh;
        }
        canvas.Restore();
    }

    private static List<string> Wrap(string text, SKFont font, float width, bool wrap)
    {
        var lines = new List<string>();
        foreach (var part in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (!wrap) { lines.Add(part); continue; }
            var line = "";
            foreach (var word in part.Split(' '))
            {
                var next = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && font.MeasureText(next) > width) { lines.Add(line); line = word; }
                else line = next;
            }
            lines.Add(line);
        }
        return wrap ? lines : [string.Join(' ', lines)];
    }
}

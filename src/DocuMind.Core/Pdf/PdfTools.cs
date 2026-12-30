using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DocuMind.Core.Common;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Security;
using SkiaSharp;

namespace DocuMind.Core.Pdf;

public sealed record PdfSource(string Path, string? Password = null);

public enum WatermarkPosition { Diagonal, Center, Top, Bottom }

public sealed record WatermarkOptions(string Text)
{
    public double FontSize { get; init; } = 60;
    public double Opacity { get; init; } = 0.18;
    public string Color { get; init; } = "#C0392B";
    public WatermarkPosition Position { get; init; } = WatermarkPosition.Diagonal;
}

public sealed record PagePlan(int SourcePage, int ExtraRotation);

/// <summary>
/// Page-level operations. Every method reads one file and writes another one; the source is never modified.
/// </summary>
public static unsafe class PdfTools
{
    public static void Merge(IReadOnlyList<PdfSource> sources, string destination, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (sources.Count < 2) throw new DocuMindException("Birleştirmek için en az iki PDF seçin.");
        BuildNew(destination, dest =>
        {
            var at = 0;
            for (var i = 0; i < sources.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var src = Open(sources[i], PdfRights.Assemble);
                at += Import(dest, src, Enumerable.Range(0, src.PageCount).ToArray(), at);
                progress?.Report((i + 1.0) / sources.Count);
            }
        });
    }

    /// <summary>Writes the listed zero-based pages, in that order, into a new file.</summary>
    public static void Extract(PdfSource source, IReadOnlyList<int> pages, string destination)
    {
        if (pages.Count == 0) throw new DocuMindException("Hiç sayfa seçilmedi.");
        using var src = Open(source, PdfRights.Assemble);
        CheckPages(pages, src.PageCount);
        BuildNew(destination, dest => Import(dest, src, [.. pages], 0));
    }

    /// <summary>Splits into one file per group and returns the created paths. Existing files are never replaced.</summary>
    public static List<string> Split(PdfSource source, IReadOnlyList<IReadOnlyList<int>> groups, string folder,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (groups.Count == 0) throw new DocuMindException("Bölme aralığı belirtilmedi.");
        SafePaths.EnsureWritable(folder);
        using var src = Open(source, PdfRights.Assemble);
        var stem = Path.GetFileNameWithoutExtension(source.Path);
        var created = new List<string>();
        for (var i = 0; i < groups.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var g = groups[i];
            CheckPages(g, src.PageCount);
            var label = g.Count == 1 ? $"sayfa {g[0] + 1}" : $"sayfa {g[0] + 1}-{g[^1] + 1}";
            var path = SafePaths.Unique(Path.Combine(folder, $"{stem} - {label}.pdf"));
            BuildNew(path, dest => Import(dest, src, [.. g], 0));
            created.Add(path);
            progress?.Report((i + 1.0) / groups.Count);
        }
        return created;
    }

    public static List<IReadOnlyList<int>> EveryN(int pageCount, int n)
    {
        if (n < 1) throw new DocuMindException("Sayfa sayısı en az 1 olmalı.");
        return Enumerable.Range(0, pageCount).Chunk(n).Select(c => (IReadOnlyList<int>)c).ToList();
    }

    /// <summary>Parses "1-3, 5, 8-" into zero-based page groups, one group per comma-separated part.</summary>
    public static List<IReadOnlyList<int>> ParseRanges(string text, int pageCount)
    {
        var groups = new List<IReadOnlyList<int>>();
        foreach (var raw in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bits = raw.Split('-', StringSplitOptions.TrimEntries);
            int from, to;
            if (bits.Length == 1 && int.TryParse(bits[0], out from)) to = from;
            else if (bits.Length == 2 && (bits[0].Length > 0 || bits[1].Length > 0))
            {
                if (!int.TryParse(bits[0].Length == 0 ? "1" : bits[0], out from) ||
                    !int.TryParse(bits[1].Length == 0 ? pageCount.ToString() : bits[1], out to))
                    throw Bad(raw);
            }
            else throw Bad(raw);
            if (from < 1 || to < 1 || from > pageCount || to > pageCount)
                throw new DocuMindException($"“{raw}” geçersiz: belge {pageCount} sayfa.");
            groups.Add(from <= to
                ? Enumerable.Range(from - 1, to - from + 1).ToArray()
                : Enumerable.Range(to - 1, from - to + 1).Reverse().ToArray());
        }
        if (groups.Count == 0) throw new DocuMindException("Sayfa aralığı yazın. Örnek: 1-3, 5, 8-");
        return groups;

        static DocuMindException Bad(string part) => new($"“{part}” anlaşılamadı. Örnek: 1-3, 5, 8-");
    }

    /// <summary>
    /// Applies deletions, a new order and rotations in one go. Bookmarks and form fields are kept only when the page
    /// set and order are unchanged; otherwise the pages are copied into a new document.
    /// </summary>
    public static void Reorganize(PdfSource source, IReadOnlyList<PagePlan> plan, string destination)
    {
        if (plan.Count == 0) throw new DocuMindException("Belgede en az bir sayfa kalmalı.");
        using var src = Open(source, PdfRights.Assemble);
        CheckPages(plan.Select(p => p.SourcePage), src.PageCount);

        var sameOrder = IsAscendingDistinct(plan);
        if (sameOrder)
        {
            // In-place edit: keeps bookmarks, links and form fields.
            lock (Pdfium.Gate)
            {
                for (var i = 0; i < plan.Count; i++) Rotate(src.Handle, plan[i].SourcePage, plan[i].ExtraRotation);
                var keep = plan.Select(p => p.SourcePage).ToHashSet();
                for (var i = src.PageCount - 1; i >= 0; i--)
                    if (!keep.Contains(i)) Pdfium.FPDFPage_Delete(src.Handle, i);
                Save(src.Handle, destination);
            }
            return;
        }
        BuildNew(destination, dest =>
        {
            Import(dest, src, plan.Select(p => p.SourcePage).ToArray(), 0);
            lock (Pdfium.Gate)
                for (var i = 0; i < plan.Count; i++) Rotate(dest, i, plan[i].ExtraRotation);
        });
    }

    private static bool IsAscendingDistinct(IReadOnlyList<PagePlan> plan)
    {
        for (var i = 1; i < plan.Count; i++)
            if (plan[i].SourcePage <= plan[i - 1].SourcePage) return false;
        return true;
    }

    private static void Rotate(nint doc, int page, int degrees)
    {
        if (degrees % 360 == 0) return;
        var p = Pdfium.FPDF_LoadPage(doc, page);
        if (p == 0) throw new DocuMindException($"{page + 1}. sayfa okunamadı.");
        Pdfium.FPDFPage_SetRotation(p, ((Pdfium.FPDFPage_GetRotation(p) + degrees / 90) % 4 + 4) % 4);
        Pdfium.FPDF_ClosePage(p);
    }

    // ---- stamping -------------------------------------------------------------------------------------------------

    public static void Watermark(PdfSource source, WatermarkOptions o, string destination)
    {
        if (string.IsNullOrWhiteSpace(o.Text)) throw new DocuMindException("Filigran metni boş olamaz.");
        if (o.Text.Length > 200) throw new DocuMindException("Filigran metni en fazla 200 karakter olabilir.");
        using var src = Open(source, PdfRights.Modify);
        var stamp = TextStamp(o.Text.Trim(), (float)o.FontSize, o.Color, (float)o.Opacity, bold: true, out var size);
        StampAll(src, stamp, page =>
        {
            var s = src.GetPageSize(page);
            var angle = o.Position == WatermarkPosition.Diagonal ? Math.Atan2(s.Height, s.Width) * 180 / Math.PI : 0;
            var available = o.Position == WatermarkPosition.Diagonal ? 0.85 * Math.Sqrt(s.Width * s.Width + s.Height * s.Height) : 0.92 * s.Width;
            var k = Math.Min(1, available / size.Width);
            double w = size.Width * k, h = size.Height * k;
            var y = o.Position switch
            {
                WatermarkPosition.Top => 24,
                WatermarkPosition.Bottom => s.Height - h - 24,
                _ => (s.Height - h) / 2
            };
            return (new ViewRect((s.Width - w) / 2, y, w, h), angle);
        }, destination);
    }

    /// <summary>Places a PNG (for example a drawn signature) at a position in view coordinates.</summary>
    public static void PlaceImage(PdfSource source, int page, byte[] image, ViewRect target, string destination)
    {
        using var src = Open(source, PdfRights.Modify);
        CheckPages([page], src.PageCount);
        using var bitmap = SKBitmap.Decode(image) ?? throw new DocuMindException("İmza görseli okunamadı.");
        var stamp = Draw(bitmap.Width, bitmap.Height, c => c.DrawBitmap(bitmap, 0, 0, new SKSamplingOptions(SKFilterMode.Linear)));
        StampPages(src, stamp, [page], _ => (target, 0), destination);
    }

    /// <summary>Writes a short text on the page (part of the page content, not a movable annotation).</summary>
    public static void PlaceText(PdfSource source, int page, string text, double x, double y, double fontSize, string color, string destination)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new DocuMindException("Metin boş olamaz.");
        using var src = Open(source, PdfRights.Modify);
        CheckPages([page], src.PageCount);
        var stamp = TextStamp(text, (float)fontSize, color, 1, bold: false, out var size);
        StampPages(src, stamp, [page], _ => (new ViewRect(x, y, size.Width, size.Height), 0), destination);
    }

    private static byte[] TextStamp(string text, float size, string color, float opacity, bool bold, out SKSize measured)
    {
        using var font = new SKFont(Documents.Fonts.Get("Segoe UI", bold, false), size);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var lineHeight = size * 1.25f;
        var width = Math.Max(1, lines.Max(l => font.MeasureText(l)));
        measured = new SKSize(width + 2, lineHeight * lines.Length);
        using var paint = new SKPaint { IsAntialias = true, Color = SKColor.Parse(color).WithAlpha((byte)(255 * Math.Clamp(opacity, 0.02f, 1))) };
        return Draw(measured.Width, measured.Height, c =>
        {
            for (var i = 0; i < lines.Length; i++)
                c.DrawText(lines[i], 1, i * lineHeight + size, SKTextAlign.Left, font, paint);
        });
    }

    private static byte[] Draw(float width, float height, Action<SKCanvas> draw)
    {
        using var ms = new MemoryStream();
        using (var doc = SKDocument.CreatePdf(ms))
        {
            draw(doc.BeginPage(width, height));
            doc.EndPage();
            doc.Close();
        }
        return ms.ToArray();
    }

    private static void StampAll(PdfFile src, byte[] stamp, Func<int, (ViewRect, double)> place, string destination)
        => StampPages(src, stamp, Enumerable.Range(0, src.PageCount), place, destination);

    private static void StampPages(PdfFile src, byte[] stamp, IEnumerable<int> pages, Func<int, (ViewRect Rect, double Angle)> place, string destination)
    {
        var stampPath = TempFiles.NewFile(".pdf");
        File.WriteAllBytes(stampPath, stamp);
        FontSubsetter.Shrink(stampPath);
        try
        {
            using var form = PdfFile.Open(stampPath);
            var fs = form.GetPageSize(0);
            lock (Pdfium.Gate)
            {
                var x = Pdfium.FPDF_NewXObjectFromPage(src.Handle, form.Handle, 0);
                if (x == 0) throw new DocuMindException("Damga sayfaya eklenemedi.");
                try
                {
                    foreach (var page in pages)
                    {
                        var (rect, angle) = place(page);
                        var p = Pdfium.FPDF_LoadPage(src.Handle, page);
                        if (p == 0) throw new DocuMindException($"{page + 1}. sayfa okunamadı.");
                        var obj = Pdfium.FPDF_NewFormObjectFromXObject(x);
                        var m = PageSpace.For(p).Place(rect, fs.Width, fs.Height, angle);
                        Pdfium.FPDFPageObj_SetMatrix(obj, &m);
                        Pdfium.FPDFPage_InsertObject(p, obj);
                        var ok = Pdfium.FPDFPage_GenerateContent(p);
                        Pdfium.FPDF_ClosePage(p);
                        if (ok == 0) throw new DocuMindException($"{page + 1}. sayfa güncellenemedi.");
                    }
                }
                finally { Pdfium.FPDF_CloseXObject(x); }
                Save(src.Handle, destination);
            }
        }
        finally { TempFiles.TryDelete(stampPath); }
    }

    // ---- annotations ----------------------------------------------------------------------------------------------

    /// <summary>Adds a highlight over the given line rectangles; <paramref name="comment"/> makes it a comment.</summary>
    public static void AddHighlight(PdfSource source, int page, IReadOnlyList<ViewRect> lines, string? comment, string color, string author, string destination)
    {
        if (lines.Count == 0) throw new DocuMindException("Önce vurgulanacak metni seçin.");
        EditPage(source, page, destination, (p, map) =>
        {
            var a = Pdfium.FPDFPage_CreateAnnot(p, Pdfium.AnnotHighlight);
            if (a == 0) throw new DocuMindException("Vurgu eklenemedi.");
            var c = SKColor.Parse(color);
            Pdfium.FPDFAnnot_SetColor(a, 0, c.Red, c.Green, c.Blue, 255);
            double l = double.MaxValue, b = double.MaxValue, r = double.MinValue, t = double.MinValue;
            foreach (var line in lines)
            {
                var (x1, y1) = map.ToPage(line.X, line.Y);
                var (x2, y2) = map.ToPage(line.Right, line.Bottom);
                float ql = (float)Math.Min(x1, x2), qr = (float)Math.Max(x1, x2), qb = (float)Math.Min(y1, y2), qt = (float)Math.Max(y1, y2);
                var q = new Pdfium.QuadPoints { X1 = ql, Y1 = qt, X2 = qr, Y2 = qt, X3 = ql, Y3 = qb, X4 = qr, Y4 = qb };
                Pdfium.FPDFAnnot_AppendAttachmentPoints(a, &q);
                l = Math.Min(l, ql); r = Math.Max(r, qr); b = Math.Min(b, qb); t = Math.Max(t, qt);
            }
            var rect = new Pdfium.RectF { Left = (float)l, Bottom = (float)b, Right = (float)r, Top = (float)t };
            Pdfium.FPDFAnnot_SetRect(a, &rect);
            Describe(a, comment, author);
            Pdfium.FPDFPage_CloseAnnot(a);
        });
    }

    /// <summary>Adds a sticky note icon at a point given in view coordinates.</summary>
    public static void AddNote(PdfSource source, int page, double x, double y, string text, string author, string destination)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new DocuMindException("Not metni boş olamaz.");
        EditPage(source, page, destination, (p, map) =>
        {
            const float s = 20;
            var (px, py) = map.ToPage(x, y);
            var a = Pdfium.FPDFPage_CreateAnnot(p, Pdfium.AnnotText);
            if (a == 0) throw new DocuMindException("Not eklenemedi.");
            var rect = new Pdfium.RectF { Left = (float)px, Right = (float)px + s, Top = (float)py, Bottom = (float)py - s };
            Pdfium.FPDFAnnot_SetRect(a, &rect);
            Pdfium.FPDFAnnot_SetColor(a, 0, 0xF4, 0xCE, 0x4B, 255);
            Pdfium.FPDFAnnot_SetFlags(a, 4 | 8 | 16); // print, no zoom, no rotate
            // A drawn icon, so the note looks the same in every reader.
            const string icon = "q 0.957 0.808 0.294 rg 0.35 0.29 0.05 RG 1 w 1 1 18 18 re B 5 14 m 15 14 l 5 10 m 15 10 l 5 6 m 11 6 l S Q";
            fixed (char* ap = icon) Pdfium.FPDFAnnot_SetAP(a, 0, ap);
            Describe(a, text.Trim(), author);
            Pdfium.FPDFPage_CloseAnnot(a);
        });
    }

    public static void RemoveAnnotation(PdfSource source, int page, int index, string destination)
        => EditPage(source, page, destination, (p, _) =>
        {
            if (Pdfium.FPDFPage_RemoveAnnot(p, index) == 0) throw new DocuMindException("Açıklama silinemedi.");
        });

    private static void Describe(nint annot, string? text, string author)
    {
        SetString(annot, "T", author);
        SetString(annot, "M", $"D:{DateTime.UtcNow:yyyyMMddHHmmss}Z");
        if (!string.IsNullOrWhiteSpace(text)) SetString(annot, "Contents", text.Trim());

        static void SetString(nint a, string key, string value)
        {
            fixed (char* v = value + "\0") Pdfium.FPDFAnnot_SetStringValue(a, key, v);
        }
    }

    private static void EditPage(PdfSource source, int page, string destination, Action<nint, PageSpace> edit)
    {
        using var src = Open(source, PdfRights.Annotate);
        CheckPages([page], src.PageCount);
        lock (Pdfium.Gate)
        {
            var p = Pdfium.FPDF_LoadPage(src.Handle, page);
            if (p == 0) throw new DocuMindException($"{page + 1}. sayfa okunamadı.");
            try { edit(p, PageSpace.For(p)); }
            finally { Pdfium.FPDF_ClosePage(p); }
            Save(src.Handle, destination);
        }
    }

    // ---- security -------------------------------------------------------------------------------------------------

    /// <summary>Protects with AES-256. The same password opens the file and grants full rights.</summary>
    public static void Protect(PdfSource source, string userPassword, string? ownerPassword, bool allowPrint, bool allowCopy, bool allowEdit, string destination)
    {
        if (string.IsNullOrEmpty(userPassword)) throw new DocuMindException("Parola boş olamaz.");
        if (userPassword.Length < 4) throw new DocuMindException("Parola en az 4 karakter olmalı.");
        var restricted = !(allowPrint && allowCopy && allowEdit);
        if (restricted && (string.IsNullOrEmpty(ownerPassword) || ownerPassword == userPassword))
            throw new DocuMindException("Yazdırma, kopyalama ya da düzenlemeyi kısıtlamak için farklı bir izin parolası belirleyin.");

        var plain = Decrypted(source);
        try
        {
            using var doc = PdfReader.Open(plain, PdfDocumentOpenMode.Modify);
            doc.SecurityHandler.SetEncryptionToV5();
            var s = doc.SecuritySettings;
            s.UserPassword = userPassword;
            s.OwnerPassword = string.IsNullOrEmpty(ownerPassword) ? userPassword : ownerPassword;
            s.PermitPrint = s.PermitFullQualityPrint = allowPrint;
            s.PermitExtractContent = allowCopy;
            s.PermitModifyDocument = s.PermitAnnotations = s.PermitAssembleDocument = s.PermitFormsFill = allowEdit;
            SafePaths.WriteAtomically(destination, doc.Save);
        }
        finally { TempFiles.TryDelete(plain); }
    }

    /// <summary>Removes protection. Needs a password that grants full rights; restrictions are never bypassed.</summary>
    public static void Unprotect(PdfSource source, string destination)
    {
        using var src = PdfFile.Open(source.Path, source.Password);
        if (!src.IsEncrypted) throw new DocuMindException("Bu PDF zaten parolasız.");
        src.Require(PdfRights.All);
        lock (Pdfium.Gate) Save(src.Handle, destination, Pdfium.SaveRemoveSecurity);
    }

    /// <summary>Temporary, normalised and unencrypted copy that PDFsharp can always parse. The caller deletes it.</summary>
    internal static string Decrypted(PdfSource source)
    {
        using var src = PdfFile.Open(source.Path, source.Password);
        src.Require(PdfRights.All);
        var temp = TempFiles.NewFile(".pdf");
        lock (Pdfium.Gate) Save(src.Handle, temp, src.IsEncrypted ? Pdfium.SaveRemoveSecurity : 0);
        return temp;
    }

    // ---- shared ---------------------------------------------------------------------------------------------------

    private static PdfFile Open(PdfSource source, PdfRights needed)
    {
        var f = PdfFile.Open(source.Path, source.Password);
        try { f.Require(needed); }
        catch { f.Dispose(); throw; }
        return f;
    }

    private static void CheckPages(IEnumerable<int> pages, int count)
    {
        foreach (var p in pages)
            if (p < 0 || p >= count) throw new DocuMindException($"Belgede {p + 1}. sayfa yok (toplam {count}).");
    }

    private static void BuildNew(string destination, Action<nint> fill)
    {
        nint doc;
        lock (Pdfium.Gate) doc = Pdfium.FPDF_CreateNewDocument();
        try
        {
            fill(doc);
            lock (Pdfium.Gate) Save(doc, destination);
        }
        finally { lock (Pdfium.Gate) Pdfium.FPDF_CloseDocument(doc); }
    }

    private static int Import(nint dest, PdfFile src, int[] pages, int at)
    {
        lock (Pdfium.Gate)
            fixed (int* p = pages)
                if (Pdfium.FPDF_ImportPagesByIndex(dest, src.Handle, p, new CULong((nuint)pages.Length), at) == 0)
                    throw new DocuMindException($"Sayfalar aktarılamadı: {Path.GetFileName(src.Path)}");
        return pages.Length;
    }

    private static void Save(nint doc, string destination, int flags = 0)
        => SafePaths.WriteAtomically(destination, temp =>
        {
            using var output = new FileStream(temp, FileMode.Create, System.IO.FileAccess.Write, FileShare.None, 1 << 16);
            var state = new WriteState(output);
            var handle = GCHandle.Alloc(state);
            try
            {
                var w = new Pdfium.FileWrite { Version = 1, WriteBlock = &WriteBlock, Param = GCHandle.ToIntPtr(handle) };
                var ok = Pdfium.FPDF_SaveAsCopy(doc, &w, new CULong((nuint)flags));
                if (state.Error is { } e) throw new IOException(e.Message, e.HResult);
                if (ok == 0) throw new DocuMindException("PDF kaydedilemedi.");
            }
            finally { handle.Free(); }
        });

    private sealed class WriteState(Stream output)
    {
        public Stream Output { get; } = output;
        public Exception? Error { get; set; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int WriteBlock(Pdfium.FileWrite* self, byte* data, CULong size)
    {
        var state = (WriteState)GCHandle.FromIntPtr(self->Param).Target!;
        try
        {
            state.Output.Write(new ReadOnlySpan<byte>(data, (int)size.Value));
            return 1;
        }
        catch (Exception e)
        {
            state.Error = e;
            return 0;
        }
    }
}

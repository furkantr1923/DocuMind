using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using DocuMind.Core.Pdf;
using DocuMind.Core.Sheets;
using DocuMind.Core.Slides;
using SkiaSharp;

namespace DocuMind.Core.Conversion;

/// <param name="Note">Limitation shown next to the choice before the user converts anything.</param>
public sealed record ConversionTarget(string Extension, string Name, string? Note = null);

public sealed record ConversionOutcome(IReadOnlyList<string> Outputs, string Engine);

/// <summary>All format conversions. The table below is also what the interface offers, so nothing else is promised.</summary>
public sealed class Converter(ExternalEngines engines)
{
    private const string BuiltIn = "Yerleşik motor";
    private const string OfficeNote = "Yerleşik motor metin, tablo ve görselleri aktarır; grafikler ve karmaşık yerleşim için Microsoft Office ya da LibreOffice kurulu olmalıdır.";
    private const string TextOnly = "Yalnızca metin aktarılır; biçim, görsel ve tablo düzeni korunmaz.";

    private static readonly ConversionTarget Pdf = new(".pdf", "PDF belgesi");
    private static readonly ConversionTarget Txt = new(".txt", "Düz metin (TXT)", TextOnly);
    private static readonly ConversionTarget Png = new(".png", "PNG görselleri", "Her sayfa ayrı görsel olarak kaydedilir.");
    private static readonly ConversionTarget Jpg = new(".jpg", "JPEG görselleri", "Her sayfa ayrı görsel olarak kaydedilir.");

    public static IReadOnlyList<ConversionTarget> TargetsFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".docx" => [Pdf with { Note = OfficeNote }, Txt],
        ".doc" => [Pdf with { Note = OfficeNote }, new(".docx", "Word belgesi (DOCX)", "Eski biçim yeni biçime çevrilir; makrolar aktarılmaz."), Txt],
        ".xlsx" or ".xls" => [Pdf with { Note = OfficeNote }, new(".csv", "CSV tablosu", "Her görünür sayfa ayrı dosya olur; biçim ve formüller korunmaz."), Txt],
        ".pptx" => [Pdf with { Note = OfficeNote }, Png with { Note = "Her slayt ayrı görsel olarak kaydedilir; grafik ve SmartArt yer tutucu olarak görünür." }, Txt],
        ".ppt" => [Pdf with { Note = OfficeNote }, new(".pptx", "PowerPoint sunusu (PPTX)", "Eski biçim yeni biçime çevrilir; makrolar aktarılmaz."), Txt],
        ".pdf" => [Png, Jpg, Txt, new(".docx", "Word belgesi (DOCX)", TextOnly)],
        ".txt" => [Pdf, new(".docx", "Word belgesi (DOCX)")],
        ".md" => [Pdf, new(".docx", "Word belgesi (DOCX)")],
        ".html" or ".htm" => [Pdf with { Note = "Edge ya da Chrome ile görünümüyle aktarılır; bulunamazsa yalnızca metin ve yapı korunur. İnternetteki görseller yüklenmez." }, Txt],
        ".xml" => [Pdf with { Note = "Dosyanın kaynağı metin olarak yazdırılır." }, Txt],
        ".csv" => [new(".xlsx", "Excel çalışma kitabı (XLSX)", "“00123” gibi kodlar metin olarak korunur."), Pdf],
        ".png" or ".jpg" or ".jpeg" or ".webp" =>
            [Pdf, .. new ConversionTarget[] { new(".png", "PNG görseli"), new(".jpg", "JPEG görseli", "Saydam alanlar beyaz olur.") }
                .Where(t => !SameImage(path, t.Extension))],
        _ => []
    };

    private static bool SameImage(string path, string ext) => Path.GetExtension(path).ToLowerInvariant().Replace(".jpeg", ".jpg") == ext;

    /// <summary>Converts one file. Outputs get a free name; nothing is overwritten.</summary>
    public ConversionOutcome Convert(string source, string targetExtension, string folder, string? password = null,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!File.Exists(source)) throw new FileNotFoundException("", source);
        if (TargetsFor(source).All(t => t.Extension != targetExtension))
            throw new DocuMindException($"{Path.GetExtension(source).TrimStart('.').ToUpperInvariant()} dosyası {targetExtension.TrimStart('.').ToUpperInvariant()} biçimine dönüştürülemiyor.");
        SafePaths.EnsureWritable(folder);
        var stem = Path.Combine(folder, Path.GetFileNameWithoutExtension(source));
        var output = SafePaths.Unique(stem + targetExtension);
        var ext = Path.GetExtension(source).ToLowerInvariant();

        if (targetExtension == ".txt")
        {
            TextFiles.Write(output, DocumentText.Extract(source, password, engines, progress, ct));
            return new([output], BuiltIn);
        }
        if (ext == ".pdf") return FromPdf(source, targetExtension, stem, output, password, progress, ct);
        if (targetExtension == ".pdf") return new([output], ToPdf(source, output, progress, ct));

        switch (ext, targetExtension)
        {
            case (".doc", ".docx") or (".ppt", ".pptx"):
                var modern = LegacyOffice.Modernize(source, engines);
                try { SafePaths.WriteAtomically(output, t => File.Copy(modern, t, true)); }
                finally { TempFiles.TryDelete(modern); }
                return new([output], BuiltIn);
            case (".csv", ".xlsx"):
                using (var csv = SheetBook.Open(source)) csv.Save(output);
                return new([output], BuiltIn);
            case (".xlsx" or ".xls", ".csv"):
                using (var book = SheetBook.Open(source))
                {
                    var files = new List<string>();
                    var visible = Enumerable.Range(0, book.SheetNames.Count).Where(s => !book.IsHidden(s) && book.RowCount(s) > 0).ToList();
                    if (visible.Count == 0) throw new DocuMindException("Çalışma kitabında veri yok.");
                    foreach (var s in visible)
                    {
                        var path = visible.Count == 1 ? output : SafePaths.Unique($"{stem} - {SafePaths.CleanName(book.SheetNames[s])}.csv");
                        TextFiles.Write(path, "\uFEFF" + book.ToCsv(s)); // the mark lets Excel recognise Turkish letters
                        files.Add(path);
                    }
                    return new(files, BuiltIn);
                }
            case (".pptx", ".png"):
                using (var deck = SlideDeck.Open(source))
                {
                    var files = new List<string>();
                    for (int i = 0, n = deck.SlideCount; i < n; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var r = deck.Render(i, 1920);
                        files.Add(SavePixels(r.Bgra, r.Width, r.Height, $"{stem} - slayt {i + 1}.png"));
                        progress?.Report((i + 1.0) / n);
                    }
                    return new(files, BuiltIn);
                }
            case (".txt" or ".md", ".docx"):
                DocxWriter.CreateNew(ReadText(source), output);
                return new([output], BuiltIn);
            default: // image to image
                using (var bmp = Images.Load(source)) Images.Save(bmp, output);
                return new([output], BuiltIn);
        }
    }

    /// <summary>Writes a PDF rendition and returns the name of the engine used.</summary>
    public string ToPdf(string source, string output, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(source).ToLowerInvariant();
        switch (ext)
        {
            case ".png" or ".jpg" or ".jpeg" or ".webp": Images.ToPdf([source], output, progress, ct); return BuiltIn;
            case ".html" or ".htm":
                var print = TempFiles.NewFile(".pdf");
                try
                {
                    if (engines.HtmlToPdf(source, print, ct))
                    {
                        SafePaths.WriteAtomically(output, t => File.Copy(print, t, true));
                        return "Tarayıcı motoru";
                    }
                }
                finally { TempFiles.TryDelete(print); }
                FlowPdfWriter.Write(Importers.FromHtml(TextFiles.Read(source).Text, Path.GetDirectoryName(Path.GetFullPath(source))), output, progress, ct);
                return BuiltIn;
            case ".txt" or ".md" or ".xml": FlowPdfWriter.Write(ReadText(source), output, progress, ct); return BuiltIn;
            case ".csv": PrintSheet(); return BuiltIn;
            case ".docx" or ".doc" or ".xlsx" or ".xls" or ".pptx" or ".ppt": break;
            default: throw new DocuMindException("Bu dosya türü PDF'e dönüştürülemiyor.");
        }

        var temp = TempFiles.NewFile(".pdf");
        try
        {
            if (engines.ToPdf(source, temp, ct) is { } engine)
            {
                SafePaths.WriteAtomically(output, t => File.Copy(temp, t, true));
                return engine;
            }
        }
        finally { TempFiles.TryDelete(temp); }

        if (ext is ".xlsx" or ".xls") PrintSheet();
        else if (ext == ".docx") FlowPdfWriter.Write(DocxReader.Read(source), output, progress, ct);
        else if (ext == ".pptx") PrintSlides(source);
        else DocumentText.WithModernCopy(source, engines, copy =>
        {
            if (ext == ".doc") FlowPdfWriter.Write(DocxReader.Read(copy), output, progress, ct);
            else PrintSlides(copy);
            return 0;
        });
        return BuiltIn;

        void PrintSheet()
        {
            using var book = SheetBook.Open(source);
            SheetPdfWriter.Write(book, output, progress, ct);
        }
        void PrintSlides(string path)
        {
            using var deck = SlideDeck.Open(path);
            deck.ExportPdf(output, progress, ct);
        }
    }

    private static RichDocument ReadText(string path)
    {
        var text = TextFiles.Read(path).Text;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".md" => Importers.FromMarkdown(text, Path.GetDirectoryName(Path.GetFullPath(path))),
            ".xml" => Importers.FromPlainText(text, monospace: true),
            _ => Importers.FromPlainText(text)
        };
    }

    private static ConversionOutcome FromPdf(string source, string target, string stem, string output, string? password, IProgress<double>? progress, CancellationToken ct)
    {
        if (target == ".docx")
        {
            var text = DocumentText.Extract(source, password, null, progress, ct);
            DocxWriter.CreateNew(Importers.FromPlainText(text), output);
            return new([output], BuiltIn);
        }
        using var pdf = PdfFile.Open(source, password);
        pdf.Require(PdfRights.Copy);
        var files = new List<string>();
        for (var i = 0; i < pdf.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var page = pdf.Render(i, 200 / 72.0);
            files.Add(SavePixels(page.Bgra, page.Width, page.Height, pdf.PageCount == 1 ? stem + target : $"{stem} - sayfa {i + 1}{target}"));
            progress?.Report((i + 1.0) / pdf.PageCount);
        }
        return new(files, BuiltIn);
    }

    private static unsafe string SavePixels(byte[] bgra, int width, int height, string path)
    {
        path = SafePaths.Unique(path);
        fixed (byte* p = bgra)
        {
            using var bmp = new SKBitmap();
            bmp.InstallPixels(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque), (nint)p, width * 4);
            Images.Save(bmp, path);
        }
        return path;
    }
}

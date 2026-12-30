using System.Text;
using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using DocuMind.Core.Pdf;
using DocuMind.Core.Sheets;
using DocuMind.Core.Slides;

namespace DocuMind.Core.Conversion;

/// <summary>Plain text of any supported document; used for TXT export, search and summaries.</summary>
public static class DocumentText
{
    public static string Extract(string path, string? password = null, ExternalEngines? engines = null, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".pdf": return FromPdf(path, password, progress, ct);
            case ".docx": return DocxReader.Read(path).ToPlainText();
            case ".doc": return WithModernCopy(path, engines, p => DocxReader.Read(p).ToPlainText());
            case ".xlsx" or ".xls":
                using (var book = SheetBook.Open(path)) return book.ToPlainText();
            case ".pptx":
                using (var deck = SlideDeck.Open(path)) return deck.ToPlainText();
            case ".ppt":
                return WithModernCopy(path, engines, p =>
                {
                    using var deck = SlideDeck.Open(p);
                    return deck.ToPlainText();
                });
            case ".html" or ".htm": return Importers.FromHtml(TextFiles.Read(path).Text).ToPlainText();
            case ".txt" or ".md" or ".csv" or ".xml": return TextFiles.Read(path).Text;
            case ".png" or ".jpg" or ".jpeg" or ".webp":
                throw new DocuMindException("Bu bir görsel. Metnini almak için önce OCR bölümünü kullanın.");
            default: throw new DocuMindException("Bu dosya türünden metin çıkarılamıyor.");
        }
    }

    internal static T WithModernCopy<T>(string path, ExternalEngines? engines, Func<string, T> use)
    {
        var copy = LegacyOffice.Modernize(path, engines);
        try { return use(copy); }
        finally { TempFiles.TryDelete(copy); }
    }

    private static string FromPdf(string path, string? password, IProgress<double>? progress, CancellationToken ct)
    {
        using var pdf = PdfFile.Open(path, password);
        pdf.Require(PdfRights.Copy);
        var sb = new StringBuilder();
        for (var i = 0; i < pdf.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            sb.AppendLine(pdf.GetText(i).ReplaceLineEndings("\n").Trim()).AppendLine();
            progress?.Report((i + 1.0) / pdf.PageCount);
        }
        if (sb.ToString().Count(char.IsLetterOrDigit) < 5)
            throw new DocuMindException("Bu PDF'te seçilebilir metin yok; büyük olasılıkla taranmış. OCR bölümüyle metne dönüştürebilirsiniz.");
        return sb.ToString().ReplaceLineEndings("\r\n").TrimEnd();
    }
}

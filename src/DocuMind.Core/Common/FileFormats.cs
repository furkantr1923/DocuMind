using System.Globalization;

namespace DocuMind.Core.Common;

public enum FileCategory { Pdf, Word, Excel, PowerPoint, Text, Image, Archive, Other }

[Flags]
public enum FormatAbility { None = 0, View = 1, Edit = 2, ToPdf = 4, ExtractText = 8 }

public sealed record FileFormat(string Extension, FileCategory Category, string Name, FormatAbility Abilities, string? Note = null);

/// <summary>The single source of truth for what DocuMind can really do with each file type.</summary>
public static class FileFormats
{
    private const FormatAbility Full = FormatAbility.View | FormatAbility.Edit | FormatAbility.ToPdf | FormatAbility.ExtractText;
    private const FormatAbility Read = FormatAbility.View | FormatAbility.ToPdf | FormatAbility.ExtractText;

    public static readonly IReadOnlyList<FileFormat> All =
    [
        new(".pdf", FileCategory.Pdf, "PDF belgesi", FormatAbility.View | FormatAbility.Edit | FormatAbility.ExtractText,
            "Sayfa işlemleri, açıklama, imza ve filigran eklenir; mevcut metin değiştirilmez."),
        new(".docx", FileCategory.Word, "Word belgesi", Full),
        new(".doc", FileCategory.Word, "Word 97-2003 belgesi", Full, "Düzenlenen kopya DOCX olarak kaydedilir."),
        new(".xlsx", FileCategory.Excel, "Excel çalışma kitabı", Full),
        new(".xls", FileCategory.Excel, "Excel 97-2003 çalışma kitabı", Full),
        new(".pptx", FileCategory.PowerPoint, "PowerPoint sunusu", Full, "Metin düzenleme, slayt silme ve sıralama desteklenir."),
        new(".ppt", FileCategory.PowerPoint, "PowerPoint 97-2003 sunusu", Full, "Düzenlenen kopya PPTX olarak kaydedilir."),
        new(".txt", FileCategory.Text, "Metin dosyası", Full),
        new(".md", FileCategory.Text, "Markdown belgesi", Full),
        new(".csv", FileCategory.Text, "CSV tablosu", Full),
        new(".html", FileCategory.Text, "HTML sayfası", Full),
        new(".htm", FileCategory.Text, "HTML sayfası", Full),
        new(".xml", FileCategory.Text, "XML dosyası", Full),
        new(".png", FileCategory.Image, "PNG görseli", Read, "Metin çıkarma OCR ile yapılır."),
        new(".jpg", FileCategory.Image, "JPEG görseli", Read, "Metin çıkarma OCR ile yapılır."),
        new(".jpeg", FileCategory.Image, "JPEG görseli", Read, "Metin çıkarma OCR ile yapılır."),
        new(".webp", FileCategory.Image, "WebP görseli", Read, "Metin çıkarma OCR ile yapılır."),
        new(".zip", FileCategory.Archive, "ZIP arşivi", FormatAbility.View),
        new(".rar", FileCategory.Archive, "RAR arşivi", FormatAbility.View, "Yalnızca listeleme ve çıkarma; RAR oluşturulamaz."),
    ];

    private static readonly Dictionary<string, FileFormat> ByExtension =
        All.ToDictionary(f => f.Extension, StringComparer.OrdinalIgnoreCase);

    public static FileFormat? Find(string path) => ByExtension.GetValueOrDefault(Path.GetExtension(path));
    public static bool IsSupported(string path) => Find(path) is not null;
    public static FileCategory CategoryOf(string path) => Find(path)?.Category ?? FileCategory.Other;

    public static string TypeName(string path)
    {
        if (Find(path) is { } f) return f.Name;
        var ext = Path.GetExtension(path).TrimStart('.');
        return ext.Length == 0 ? "Dosya" : ext.ToUpperInvariant() + " dosyası";
    }

    public static string CategoryName(FileCategory c) => c switch
    {
        FileCategory.Pdf => "PDF",
        FileCategory.Word => "Word",
        FileCategory.Excel => "Excel",
        FileCategory.PowerPoint => "PowerPoint",
        FileCategory.Text => "Metin ve veri",
        FileCategory.Image => "Görsel",
        FileCategory.Archive => "Arşiv",
        _ => "Diğer"
    };

    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static string SizeText(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return v.ToString(u == 0 ? "0" : "0.#", Tr) + " " + units[u];
    }
}

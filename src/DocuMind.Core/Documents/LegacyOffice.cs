using b2xtranslator.StructuredStorage.Reader;
using DocuMind.Core.Common;
using DocuMind.Core.Conversion;

namespace DocuMind.Core.Documents;

/// <summary>
/// Opens the binary Office 97-2003 formats by translating them into a temporary DOCX/PPTX copy: with Microsoft Office or
/// LibreOffice when installed, otherwise with the built-in readers. The original file is
/// never changed, and edits are saved in the modern format.
/// </summary>
public static class LegacyOffice
{
    public static bool IsLegacy(string path) => Path.GetExtension(path).ToLowerInvariant() is ".doc" or ".ppt";
    public static string ModernExtension(string path) => Path.GetExtension(path).Equals(".ppt", StringComparison.OrdinalIgnoreCase) ? ".pptx" : ".docx";

    /// <summary>Path of a temporary modern copy; the caller deletes it when done.</summary>
    public static string Modernize(string path, ExternalEngines? engines = null)
    {
        var ppt = ModernExtension(path) == ".pptx";
        var output = TempFiles.NewFile(ModernExtension(path));
        using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            Span<byte> sig = stackalloc byte[8];
            var n = s.Read(sig);
            if (n >= 2 && sig[0] == 'P' && sig[1] == 'K') // a modern file with an old extension
            {
                s.Position = 0;
                using var o = File.Create(output);
                s.CopyTo(o);
                return output;
            }
            if (n >= 5 && sig[0] == '{' && sig[1] == '\\' && sig[2] == 'r')
                throw new DocuMindException("Bu dosya aslında RTF biçiminde. Word'de DOCX olarak kaydedip yeniden deneyin.");
            if (n < 8 || sig[0] != 0xD0 || sig[1] != 0xCF)
                throw new DocuMindException(ppt ? "PPT dosyası bozuk ya da geçerli değil." : "DOC dosyası bozuk ya da geçerli değil.");
        }

        if (engines?.Modernize(path, output) == true) return output;

        Exception? failure = null;
        // The translator walks deeply nested structures; a separate thread gives it a larger stack.
        var worker = new Thread(() =>
        {
            try
            {
                if (ppt) { Slides.PptReader.ToPptx(path, output); return; }
                using var reader = new StructuredStorageReader(path);
                ConvertDoc(reader, output);
            }
            catch (Exception e) { failure = e; }
        }, 16 * 1024 * 1024) { IsBackground = true };
        worker.Start();
        if (!worker.Join(TimeSpan.FromSeconds(90))) failure = new TimeoutException();
        if (failure is null && File.Exists(output)) return output;

        TempFiles.TryDelete(output);
        if (failure is DocuMindException known) throw known;
        Log.Warn("Eski Office dosyası dönüştürülemedi.", failure);
        var app = ppt ? "PowerPoint" : "Word";
        throw new DocuMindException(failure?.GetType().Name.Contains("Encrypt") == true || failure?.Message.Contains("encrypt", StringComparison.OrdinalIgnoreCase) == true
            ? $"Bu dosya parola korumalı. Parolayı {app} içinde kaldırıp yeniden deneyin."
            : $"Bu eski {app} dosyası yerleşik dönüştürücüyle açılamadı. Dosyayı {app} ya da LibreOffice'te {ModernExtension(path).TrimStart('.').ToUpperInvariant()} olarak kaydederseniz açılır.", failure!);
    }

    private static void ConvertDoc(StructuredStorageReader reader, string output)
    {
        var doc = new b2xtranslator.DocFileFormat.WordDocument(reader);
        var docx = b2xtranslator.OpenXmlLib.WordprocessingML.WordprocessingDocument.Create(output, b2xtranslator.OpenXmlLib.OpenXmlPackage.DocumentType.Document);
        try { b2xtranslator.WordprocessingMLMapping.Converter.Convert(doc, docx); } // closes the package itself
        catch { docx.Dispose(); throw; }
    }
}

using System.Runtime.InteropServices;
using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using DocuMind.Core.Pdf;
using SkiaSharp;

namespace DocuMind.Core.Ocr;

public sealed record OcrPage(int Page, string Text, int Confidence);
public sealed record OcrResult(IReadOnlyList<OcrPage> Pages)
{
    public string Text => string.Join("\n\n", Pages.Select(p => p.Text.Trim())).Trim();
    /// <summary>Average confidence (0–100) over pages that contain text.</summary>
    public int Confidence => Pages.Where(p => p.Text.Length > 0).Select(p => p.Confidence).DefaultIfEmpty(0).Sum() / Math.Max(1, Pages.Count(p => p.Text.Length > 0));
}

public sealed record OcrLanguage(string Code, string Name);

/// <summary>Offline text recognition with Tesseract 5. No account, no internet, no paid service.</summary>
public static unsafe partial class OcrEngine
{
    private const string Lib = "documind_ocr";

    static OcrEngine() => NativeLibrary.SetDllImportResolver(typeof(OcrEngine).Assembly, static (name, assembly, path) =>
    {
        if (name != Lib) return 0;
        if (NativeLibrary.TryLoad(Lib, assembly, path, out var h)) return h;
        // Development on Linux uses the distribution's own library.
        return !OperatingSystem.IsWindows() && NativeLibrary.TryLoad("libtesseract.so.5", out h) ? h : 0;
    });

    [LibraryImport(Lib)] private static partial nint TessBaseAPICreate();
    [LibraryImport(Lib)] private static partial void TessBaseAPIDelete(nint api);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] private static partial int TessBaseAPIInit3(nint api, string dataPath, string language);
    [LibraryImport(Lib)] private static partial void TessBaseAPISetPageSegMode(nint api, int mode);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] private static partial int TessBaseAPISetVariable(nint api, string name, string value);
    [LibraryImport(Lib)] private static partial void TessBaseAPISetImage(nint api, byte* data, int width, int height, int bytesPerPixel, int bytesPerLine);
    [LibraryImport(Lib)] private static partial void TessBaseAPISetSourceResolution(nint api, int dpi);
    [LibraryImport(Lib)] private static partial nint TessBaseAPIGetUTF8Text(nint api);
    [LibraryImport(Lib)] private static partial int TessBaseAPIMeanTextConf(nint api);
    [LibraryImport(Lib)] private static partial void TessBaseAPIClear(nint api);
    [LibraryImport(Lib)] private static partial void TessDeleteText(nint text);

    // ---- languages ------------------------------------------------------------------------------------------------

    private static string Bundled => Path.Combine(AppPaths.BundledAssets, "tessdata");

    private static readonly Dictionary<string, string> Names = new()
    {
        ["tur"] = "Türkçe", ["eng"] = "İngilizce", ["deu"] = "Almanca", ["fra"] = "Fransızca", ["spa"] = "İspanyolca", ["ita"] = "İtalyanca",
        ["rus"] = "Rusça", ["ara"] = "Arapça", ["aze"] = "Azerbaycanca", ["por"] = "Portekizce", ["nld"] = "Felemenkçe", ["osd"] = ""
    };

    public static List<OcrLanguage> Languages() => new[] { Bundled, AppPaths.UserTessdata }.Where(Directory.Exists)
        .SelectMany(d => Directory.EnumerateFiles(d, "*.traineddata")).Select(f => Path.GetFileNameWithoutExtension(f)).Distinct()
        .Where(c => Names.GetValueOrDefault(c, c).Length > 0).Select(c => new OcrLanguage(c, Names.GetValueOrDefault(c, c)))
        .OrderBy(l => l.Code == "tur" ? 0 : l.Code == "eng" ? 1 : 2).ThenBy(l => l.Name).ToList();

    /// <summary>Tesseract reads all languages from one folder, so mixed selections are gathered in the user folder.</summary>
    private static string DataFolder(string language)
    {
        var codes = language.Split('+');
        if (codes.All(c => File.Exists(Path.Combine(Bundled, c + ".traineddata")))) return Bundled;
        foreach (var c in codes)
        {
            var user = Path.Combine(AppPaths.UserTessdata, c + ".traineddata");
            var ours = Path.Combine(Bundled, c + ".traineddata");
            if (File.Exists(user)) continue;
            if (!File.Exists(ours)) throw new DocuMindException($"OCR dil dosyası bulunamadı: {c}.traineddata");
            File.Copy(ours, user);
        }
        return AppPaths.UserTessdata;
    }

    // ---- recognition ----------------------------------------------------------------------------------------------

    public static OcrResult Recognize(string path, string language = "tur+eng", string? password = null, IReadOnlyList<int>? pages = null,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var session = new Session(DataFolder(language), language);
        var results = new List<OcrPage>();
        if (FileFormats.CategoryOf(path) == FileCategory.Image)
        {
            using var bmp = Images.Load(path);
            ct.ThrowIfCancellationRequested();
            results.Add(session.Read(bmp, 0, ct));
            progress?.Report(1);
        }
        else if (FileFormats.CategoryOf(path) == FileCategory.Pdf)
        {
            using var pdf = PdfFile.Open(path, password);
            pdf.Require(PdfRights.Copy);
            var list = pages ?? Enumerable.Range(0, pdf.PageCount).ToArray();
            for (var i = 0; i < list.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var page = pdf.Render(list[i], 300 / 72.0);
                fixed (byte* p = page.Bgra)
                {
                    using var bmp = new SKBitmap();
                    bmp.InstallPixels(new SKImageInfo(page.Width, page.Height, SKColorType.Bgra8888, SKAlphaType.Opaque), (nint)p, page.Stride);
                    results.Add(session.Read(bmp, list[i], ct));
                }
                progress?.Report((i + 1.0) / list.Count);
            }
        }
        else throw new DocuMindException("OCR yalnızca PNG, JPG, JPEG, WEBP ve PDF dosyalarıyla çalışır.");
        return new OcrResult(results);
    }

    private sealed class Session : IDisposable
    {
        private nint _api;

        public Session(string folder, string language)
        {
            _api = TessBaseAPICreate();
            if (TessBaseAPIInit3(_api, folder, language) != 0)
            {
                Dispose();
                throw new DocuMindException("OCR motoru başlatılamadı. Dil dosyaları eksik ya da bozuk olabilir.");
            }
            TessBaseAPISetVariable(_api, "debug_file", OperatingSystem.IsWindows() ? "NUL" : "/dev/null");
            TessBaseAPISetPageSegMode(_api, 3);
        }

        public OcrPage Read(SKBitmap source, int page, CancellationToken ct)
        {
            // Small screenshots and photos are enlarged: Tesseract works best with letters about 30 px tall.
            var k = source.Width < 1000 ? Math.Min(3, 1800.0 / source.Width) : Math.Min(1, 5000.0 / Math.Max(source.Width, source.Height));
            int w = Math.Max(1, (int)(source.Width * k)), h = Math.Max(1, (int)(source.Height * k));
            using var gray = new SKBitmap(new SKImageInfo(w, h, SKColorType.Gray8, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(gray))
            {
                canvas.Clear(SKColors.White);
                using var image = SKImage.FromBitmap(source);
                canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell), null);
            }
            var pixels = gray.GetPixelSpan();
            InvertIfDark(pixels);
            ct.ThrowIfCancellationRequested();
            fixed (byte* p = pixels)
            {
                TessBaseAPISetImage(_api, p, w, h, 1, gray.RowBytes);
                TessBaseAPISetSourceResolution(_api, 300);
                var ptr = TessBaseAPIGetUTF8Text(_api);
                var text = ptr == 0 ? "" : Marshal.PtrToStringUTF8(ptr) ?? "";
                if (ptr != 0) TessDeleteText(ptr);
                var confidence = TessBaseAPIMeanTextConf(_api);
                TessBaseAPIClear(_api);
                return new OcrPage(page, text.Trim(), Math.Clamp(confidence, 0, 100));
            }
        }

        /// <summary>Light text on a dark background (dark-mode screenshots) is turned into dark on light.</summary>
        private static void InvertIfDark(Span<byte> pixels)
        {
            long sum = 0;
            for (var i = 0; i < pixels.Length; i += 7) sum += pixels[i];
            if (sum / (pixels.Length / 7 + 1) >= 100) return;
            for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(255 - pixels[i]);
        }

        public void Dispose()
        {
            if (_api != 0) TessBaseAPIDelete(_api);
            _api = 0;
        }
    }
}

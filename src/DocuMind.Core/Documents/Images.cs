using DocuMind.Core.Common;
using SkiaSharp;

namespace DocuMind.Core.Documents;

public static class Images
{
    /// <summary>Decodes an image and applies its EXIF orientation. Oversized images are refused, not half-loaded.</summary>
    public static SKBitmap Load(string path)
    {
        using var data = SKData.Create(path) ?? throw new FileNotFoundException("", path);
        using var codec = SKCodec.Create(data) ?? throw new DocuMindException($"Görsel okunamadı: {Path.GetFileName(path)}. Dosya bozuk olabilir.");
        if ((long)codec.Info.Width * codec.Info.Height > 200_000_000) throw new DocuMindException("Görsel çok büyük (200 megapikselden fazla).");
        var origin = codec.EncodedOrigin;
        var bmp = SKBitmap.Decode(codec, new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul))
            ?? throw new DocuMindException($"Görsel çözülemedi: {Path.GetFileName(path)}");
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default) return bmp;
        using (bmp)
        {
            var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            int w = bmp.Width, h = bmp.Height;
            var result = new SKBitmap(new SKImageInfo(swap ? h : w, swap ? w : h, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var c = new SKCanvas(result);
            c.SetMatrix(origin switch
            {
                SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
                SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
                SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
                SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
                _ => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1)
            });
            c.DrawBitmap(bmp, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
            return result;
        }
    }

    public static void Save(SKBitmap bitmap, string destination, int quality = 92)
    {
        var jpeg = Path.GetExtension(destination).ToLowerInvariant() is ".jpg" or ".jpeg";
        SKBitmap? flat = null;
        try
        {
            if (jpeg && bitmap.AlphaType != SKAlphaType.Opaque) // JPEG has no transparency: put it on white
            {
                flat = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                using var c = new SKCanvas(flat);
                c.Clear(SKColors.White);
                c.DrawBitmap(bitmap, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
            }
            using var image = SKImage.FromBitmap(flat ?? bitmap);
            using var data = image.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, quality);
            SafePaths.WriteAtomically(destination, t =>
            {
                using var o = File.Create(t);
                data.SaveTo(o);
            });
        }
        finally { flat?.Dispose(); }
    }

    /// <summary>One image per A4 page, centred, never enlarged beyond its natural size at 96 dpi.</summary>
    public static void ToPdf(IReadOnlyList<string> images, string destination, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (images.Count == 0) throw new DocuMindException("Görsel seçilmedi.");
        SafePaths.WriteAtomically(destination, temp =>
        {
            using var stream = new SKFileWStream(temp);
            using var pdf = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata { Creator = "DocuMind", Producer = "DocuMind", RasterDpi = 300, EncodingQuality = 92, Creation = DateTime.Now })
                ?? throw new DocuMindException("PDF oluşturulamadı.");
            for (var i = 0; i < images.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var bmp = Load(images[i]);
                using var image = SKImage.FromBitmap(bmp);
                var landscape = bmp.Width > bmp.Height;
                float pw = landscape ? 842 : 595, ph = landscape ? 595 : 842;
                const float margin = 28;
                var k = Math.Min(0.75f, Math.Min((pw - 2 * margin) / bmp.Width, (ph - 2 * margin) / bmp.Height));
                float w = bmp.Width * k, h = bmp.Height * k;
                var canvas = pdf.BeginPage(pw, ph);
                canvas.DrawImage(image, SKRect.Create((pw - w) / 2, (ph - h) / 2, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), null);
                pdf.EndPage();
                progress?.Report((i + 1.0) / images.Count);
            }
            pdf.Close();
        });
    }
}

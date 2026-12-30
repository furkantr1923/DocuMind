using DocuMind.Core.Common;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace DocuMind.Core.Pdf;

public enum CompressionLevel { Light, Balanced, Strong }

public sealed record CompressionResult(long Before, long After, int ImagesRecompressed)
{
    public double SavedPercent => Before == 0 ? 0 : 100.0 * (Before - After) / Before;
}

/// <summary>
/// Shrinks a PDF by re-encoding large photographic images and deflating page content. Text and vector graphics stay as
/// they are, so pages remain sharp and searchable.
/// </summary>
public static class PdfCompressor
{
    /// <returns>Null when the file cannot be made smaller; in that case nothing is written.</returns>
    public static CompressionResult? Compress(PdfSource source, CompressionLevel level, string destination,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var (maxSide, quality) = level switch
        {
            CompressionLevel.Light => (2400, 85),
            CompressionLevel.Balanced => (1700, 72),
            _ => (1100, 55)
        };
        var before = new FileInfo(source.Path).Length;
        var plain = PdfTools.Decrypted(source);
        var output = TempFiles.NewFile(".pdf");
        try
        {
            var images = 0;
            using (var doc = PdfReader.Open(plain, PdfDocumentOpenMode.Modify))
            {
                doc.Options.CompressContentStreams = true;
                doc.Options.NoCompression = false;
                doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
                doc.Options.UseFlateDecoderForJpegImages = PdfUseFlateDecoderForJpegImages.Never;

                var candidates = doc.Internals.GetAllObjects().OfType<PdfDictionary>()
                    .Where(d => d.Stream is not null && d.Elements.GetName("/Subtype") == "/Image").ToList();
                for (var i = 0; i < candidates.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    try { if (Shrink(candidates[i], maxSide, quality)) images++; }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        Log.Warn("Bir görsel sıkıştırılamadı, olduğu gibi bırakıldı.", e);
                    }
                    progress?.Report((i + 1.0) / candidates.Count * 0.9);
                }
                doc.Save(output);
            }

            // PDFium's own writer is sometimes the smaller of the two for files without images.
            var best = new FileInfo(plain).Length < new FileInfo(output).Length ? plain : output;
            var after = new FileInfo(best).Length;
            progress?.Report(1);
            if (after >= before * 0.99) return null;
            using (PdfFile.Open(best)) { } // never hand over a file that does not open
            SafePaths.WriteAtomically(destination, t => File.Copy(best, t, true));
            return new CompressionResult(before, after, images);
        }
        finally
        {
            TempFiles.TryDelete(plain);
            TempFiles.TryDelete(output);
        }
    }

    private static bool Shrink(PdfDictionary image, int maxSide, int quality)
    {
        int w = image.Elements.GetInteger("/Width"), h = image.Elements.GetInteger("/Height");
        if (w < 64 || h < 64 || image.Elements.GetBoolean("/ImageMask")) return false;
        if (image.Elements.ContainsKey("/Decode") || image.Elements.ContainsKey("/Mask")) return false;

        using var bitmap = Decode(image, w, h);
        if (bitmap is null) return false;

        var k = Math.Min(1.0, (double)maxSide / Math.Max(bitmap.Width, bitmap.Height));
        SKBitmap? resized = null;
        try
        {
            if (k < 1)
                resized = bitmap.Resize(new SKImageInfo(Math.Max(1, (int)(bitmap.Width * k)), Math.Max(1, (int)(bitmap.Height * k)), SKColorType.Rgba8888, SKAlphaType.Opaque),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            var final = resized ?? bitmap;
            using var data = SKImage.FromBitmap(final).Encode(SKEncodedImageFormat.Jpeg, quality);
            if (data is null || data.Size >= image.Stream!.Length * 0.92) return false;

            image.Stream.Value = data.ToArray();
            image.Elements.SetInteger("/Length", (int)data.Size);
            image.Elements.SetInteger("/Width", final.Width);
            image.Elements.SetInteger("/Height", final.Height);
            image.Elements.SetInteger("/BitsPerComponent", 8);
            image.Elements.SetName("/ColorSpace", "/DeviceRGB");
            image.Elements.SetName("/Filter", "/DCTDecode");
            image.Elements.Remove("/DecodeParms");
            return true;
        }
        finally { resized?.Dispose(); }
    }

    /// <summary>Decodes plain RGB/grey JPEG and Flate images. CMYK, JPEG 2000 and indexed images are left alone.</summary>
    private static SKBitmap? Decode(PdfDictionary image, int w, int h)
    {
        var filter = image.Elements.GetValue("/Filter") switch
        {
            PdfName n => n.Value,
            PdfArray { Elements.Count: 1 } a => a.Elements.GetName(0),
            _ => null
        };
        var channels = Channels(image);
        if (channels == 0) return null;

        if (filter == "/DCTDecode")
        {
            var decoded = SKBitmap.Decode(image.Stream!.Value);
            if (decoded is null) return null;
            if (decoded.ColorType == SKColorType.Rgba8888) return decoded;
            using (decoded) return decoded.Copy(SKColorType.Rgba8888);
        }
        if (filter != "/FlateDecode" || image.Elements.GetInteger("/BitsPerComponent") != 8) return null;

        var raw = image.Stream!.UnfilteredValue;
        if (raw is null || raw.Length < w * h * channels) return null;
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var span = bmp.GetPixelSpan();
        for (int i = 0, s = 0, d = 0; i < w * h; i++, s += channels, d += 4)
        {
            span[d] = raw[s];
            span[d + 1] = raw[channels == 1 ? s : s + 1];
            span[d + 2] = raw[channels == 1 ? s : s + 2];
            span[d + 3] = 255;
        }
        return bmp;
    }

    private static int Channels(PdfDictionary image)
    {
        PdfItem? cs = image.Elements.GetValue("/ColorSpace");
        if (cs is PdfReference r) cs = r.Value;
        if (cs is PdfName n) return n.Value switch { "/DeviceRGB" => 3, "/DeviceGray" => 1, _ => 0 };
        if (cs is PdfArray a && a.Elements.Count == 2 && a.Elements.GetName(0) == "/ICCBased")
        {
            var profile = a.Elements.GetDictionary(1);
            return profile?.Elements.GetInteger("/N") is 1 or 3 ? profile.Elements.GetInteger("/N") : 0;
        }
        if (cs is PdfArray cal && cal.Elements.Count == 2)
            return cal.Elements.GetName(0) switch { "/CalRGB" => 3, "/CalGray" => 1, _ => 0 };
        return 0;
    }
}

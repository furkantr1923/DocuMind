using System.Text;
using DocuMind.Core.Common;

namespace DocuMind.Core.Documents;

public sealed record TextContent(string Text, Encoding Encoding, bool HasBom, string NewLine);

/// <summary>Reads and writes text while keeping the original encoding and line endings.</summary>
public static class TextFiles
{
    public const long MaxEditableBytes = 20 * 1024 * 1024;

    static TextFiles() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static TextContent Read(string path)
    {
        var size = new FileInfo(path).Length;
        if (size > MaxEditableBytes)
            throw new DocuMindException($"Metin dosyası çok büyük ({FileFormats.SizeText(size)}). Sınır {FileFormats.SizeText(MaxEditableBytes)}.");
        byte[] bytes;
        using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            bytes = new byte[s.Length];
            s.ReadExactly(bytes);
        }
        var (enc, skip) = Detect(bytes);
        var text = enc.GetString(bytes, skip, bytes.Length - skip);
        if (text.AsSpan(0, Math.Min(text.Length, 4096)).Count('\0') > 0) throw new DocuMindException("Bu dosya düz metin içermiyor.");
        var newline = text.Contains("\r\n") ? "\r\n" : text.Contains('\n') ? "\n" : "\r\n";
        return new TextContent(text, enc, skip > 0, newline);
    }

    public static void Write(string path, string text, TextContent? like = null)
    {
        var enc = like?.Encoding ?? new UTF8Encoding(false);
        if (like is not null) text = text.ReplaceLineEndings(like.NewLine);
        // Characters the old encoding cannot hold would be lost silently, so switch to UTF-8 instead.
        if (enc.GetString(enc.GetBytes(text)) != text) enc = new UTF8Encoding(true);
        var bom = like?.HasBom == true || enc is UTF8Encoding { Preamble.Length: > 0 } ? enc.GetPreamble() : [];
        SafePaths.WriteAtomically(path, t => File.WriteAllBytes(t, [.. bom, .. enc.GetBytes(text)]));
    }

    private static (Encoding, int) Detect(byte[] b)
    {
        if (b is [0xEF, 0xBB, 0xBF, ..]) return (new UTF8Encoding(true), 3);
        if (b is [0xFF, 0xFE, ..]) return (Encoding.Unicode, 2);
        if (b is [0xFE, 0xFF, ..]) return (Encoding.BigEndianUnicode, 2);
        try
        {
            new UTF8Encoding(false, true).GetCharCount(b);
            return (new UTF8Encoding(false), 0);
        }
        catch (DecoderFallbackException) { return (Encoding.GetEncoding(1254), 0); } // Turkish (Windows)
    }
}

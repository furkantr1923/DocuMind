using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using DocuMind.Core.Common;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace DocuMind.Core.Pdf;

/// <summary>
/// The PDF writer embeds complete fonts, which adds megabytes per typeface. This pass blanks the outlines of glyphs that
/// the document does not use. Glyph numbers stay the same, so text, search and copy are unaffected.
/// </summary>
internal static partial class FontSubsetter
{
    /// <summary>Shrinks a file in place. On any doubt the original is kept: a larger PDF is better than a broken one.</summary>
    public static void Shrink(string path)
    {
        var output = TempFiles.NewFile(".pdf");
        try
        {
            using (var doc = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
            {
                var used = new Dictionary<PdfDictionary, HashSet<int>>();
                var names = new Dictionary<PdfDictionary, string>();
                var unknown = new HashSet<PdfDictionary>(); // glyph usage unknown: leave the font alone
                foreach (var font in doc.Internals.GetAllObjects().OfType<PdfDictionary>().Where(d => d.Elements.GetName("/Subtype") == "/Type0"))
                {
                    var cid = font.Elements.GetArray("/DescendantFonts")?.Elements.GetDictionary(0);
                    var file = cid?.Elements.GetDictionary("/FontDescriptor")?.Elements.GetDictionary("/FontFile2");
                    var map = font.Elements.GetDictionary("/ToUnicode");
                    if (file?.Stream is null) continue;
                    if (map?.Stream is null) { unknown.Add(file); continue; }
                    names[file] = cid!.Elements.GetDictionary("/FontDescriptor")!.Elements.GetName("/FontName").TrimStart('/').Split('+')[^1]; // without the "ABCDEF+" tag
                    if (!used.TryGetValue(file, out var set)) used[file] = set = [0];
                    CollectGlyphs(System.Text.Encoding.ASCII.GetString(map.Stream.UnfilteredValue), set);
                    CollectWidths(cid!.Elements.GetArray("/W"), set);
                }
                foreach (var file in unknown) used.Remove(file);
                if (used.Count == 0) return;
                foreach (var (file, glyphs) in used)
                {
                    if (Subset(file.Stream!.UnfilteredValue, glyphs, names[file]) is not { } small) continue;
                    file.Stream.Value = small;
                    file.Elements.Remove("/Filter");
                    file.Elements.Remove("/DecodeParms");
                    file.Elements.SetInteger("/Length", small.Length);
                    file.Elements.SetInteger("/Length1", small.Length);
                    file.Stream.Zip();
                }
                doc.Options.CompressContentStreams = true;
                doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
                doc.Save(output);
            }
            using (var before = PdfFile.Open(path))
            using (var after = PdfFile.Open(output))
                if (before.PageCount != after.PageCount || before.GetText(0) != after.GetText(0)) return;
            if (new FileInfo(output).Length < new FileInfo(path).Length) File.Copy(output, path, true);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Log.Warn("Yazı tipleri küçültülemedi; PDF olduğu gibi bırakıldı.", e); }
        finally { TempFiles.TryDelete(output); }
    }

    [GeneratedRegex(@"beginbf(char|range)(.*?)endbf", RegexOptions.Singleline)] private static partial Regex Blocks();
    [GeneratedRegex(@"<([0-9A-Fa-f]+)>")] private static partial Regex Hex();

    private static void CollectGlyphs(string cmap, HashSet<int> set)
    {
        foreach (Match block in Blocks().Matches(cmap))
            foreach (var line in block.Groups[2].Value.Split('\n'))
            {
                var h = Hex().Matches(line);
                if (h.Count < 2) continue;
                int from = int.Parse(h[0].Groups[1].Value, NumberStyles.HexNumber), to = block.Groups[1].Value == "range" ? int.Parse(h[1].Groups[1].Value, NumberStyles.HexNumber) : from;
                for (var g = from; g <= to && g < 65536; g++) set.Add(g);
            }
    }

    private static void CollectWidths(PdfArray? w, HashSet<int> set)
    {
        for (var i = 0; w is not null && i + 1 < w.Elements.Count;)
        {
            var first = w.Elements.GetInteger(i);
            var next = w.Elements[i + 1] is PdfReference r ? r.Value : w.Elements[i + 1];
            if (next is PdfArray list)
            {
                for (var k = 0; k < list.Elements.Count; k++) set.Add(first + k);
                i += 2;
            }
            else i += 3; // a range of equal widths is only a default, not a sign of use
        }
    }

    /// <summary>Returns null for fonts that are not plain TrueType.</summary>
    private static byte[]? Subset(byte[] font, HashSet<int> glyphs, string name)
    {
        ushort U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(at));
        uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at));
        var start = 0;
        if (U32(0) == 0x74746366) // "ttcf": Windows ships fonts such as Cambria as collections, take the member that was used
        {
            start = Enumerable.Range(0, (int)U32(8)).Select(i => (int)U32(12 + i * 4)).FirstOrDefault(o => PostScriptName(font, o) == name, -1);
            if (start < 0) return null;
        }
        if (U32(start) is not (0x00010000 or 0x74727565)) return null;
        var tables = Tables(font, start);
        if (!tables.ContainsKey("glyf") || !tables.ContainsKey("loca") || !tables.ContainsKey("head") || !tables.ContainsKey("maxp")) return null;

        int count = U16(tables["maxp"].Offset + 4), loca = tables["loca"].Offset, glyf = tables["glyf"].Offset;
        var wide = U16(tables["head"].Offset + 50) == 1;
        int At(int g) => wide ? (int)U32(loca + g * 4) : U16(loca + g * 2) * 2;

        // Accented letters are often built from other glyphs, which have to stay as well.
        var queue = new Queue<int>(glyphs);
        while (queue.TryDequeue(out var g))
        {
            if (g >= count || At(g + 1) - At(g) < 10) continue;
            var p = glyf + At(g);
            if (BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(p)) >= 0) continue;
            p += 10;
            int flags;
            do
            {
                flags = U16(p);
                int part = U16(p + 2);
                if (glyphs.Add(part)) queue.Enqueue(part);
                p += 4 + ((flags & 1) != 0 ? 4 : 2) + ((flags & 8) != 0 ? 2 : (flags & 0x40) != 0 ? 4 : (flags & 0x80) != 0 ? 8 : 0);
            } while ((flags & 0x20) != 0);
        }

        var data = new MemoryStream();
        var offsets = new byte[(count + 1) * 4];
        for (var g = 0; g < count; g++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(offsets.AsSpan(g * 4), (uint)data.Length);
            if (glyphs.Contains(g)) data.Write(font, glyf + At(g), At(g + 1) - At(g));
            while (data.Length % 4 != 0) data.WriteByte(0);
        }
        BinaryPrimitives.WriteUInt32BigEndian(offsets.AsSpan(count * 4), (uint)data.Length);

        var head = font.AsSpan(tables["head"].Offset, tables["head"].Length).ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(8), 0);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1);
        var keep = new SortedDictionary<string, byte[]>(StringComparer.Ordinal) { ["glyf"] = data.ToArray(), ["loca"] = offsets, ["head"] = head };
        foreach (var table in new[] { "cvt ", "fpgm", "hhea", "hmtx", "maxp", "prep", "cmap", "OS/2", "post", "name" })
            if (tables.TryGetValue(table, out var t) && (table is not ("post" or "name" or "cmap") || t.Length < 4096)) keep[table] = font.AsSpan(t.Offset, t.Length).ToArray();
        return Assemble(keep);
    }

    private static Dictionary<string, (int Offset, int Length)> Tables(byte[] font, int start)
    {
        var tables = new Dictionary<string, (int Offset, int Length)>();
        for (int i = 0, n = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(start + 4)); i < n; i++)
        {
            var entry = font.AsSpan(start + 12 + i * 16, 16);
            tables[System.Text.Encoding.ASCII.GetString(entry[..4])] = ((int)BinaryPrimitives.ReadUInt32BigEndian(entry[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(entry[12..]));
        }
        return tables;
    }

    private static string? PostScriptName(byte[] font, int start)
    {
        if (!Tables(font, start).TryGetValue("name", out var t)) return null;
        ushort U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(at));
        for (int i = 0, n = U16(t.Offset + 2); i < n; i++)
        {
            var record = t.Offset + 6 + i * 12;
            if (U16(record + 6) != 6) continue;
            var text = font.AsSpan(t.Offset + U16(t.Offset + 4) + U16(record + 10), U16(record + 8));
            return (U16(record) == 1 ? System.Text.Encoding.ASCII : System.Text.Encoding.BigEndianUnicode).GetString(text);
        }
        return null;
    }

    private static byte[] Assemble(SortedDictionary<string, byte[]> tables)
    {
        int n = tables.Count, log = (int)Math.Floor(Math.Log2(n)), at = 12 + n * 16;
        var result = new byte[at + tables.Values.Sum(t => (t.Length + 3) / 4 * 4)];
        var span = result.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(span[4..], (ushort)n);
        BinaryPrimitives.WriteUInt16BigEndian(span[6..], (ushort)(16 << log));
        BinaryPrimitives.WriteUInt16BigEndian(span[8..], (ushort)log);
        BinaryPrimitives.WriteUInt16BigEndian(span[10..], (ushort)(n * 16 - (16 << log)));
        int entry = 12, headAt = 0;
        foreach (var (name, bytes) in tables)
        {
            System.Text.Encoding.ASCII.GetBytes(name, span[entry..]);
            bytes.CopyTo(span[at..]);
            BinaryPrimitives.WriteUInt32BigEndian(span[(entry + 4)..], Sum(result.AsSpan(at, (bytes.Length + 3) / 4 * 4)));
            BinaryPrimitives.WriteUInt32BigEndian(span[(entry + 8)..], (uint)at);
            BinaryPrimitives.WriteUInt32BigEndian(span[(entry + 12)..], (uint)bytes.Length);
            if (name == "head") headAt = at;
            at += (bytes.Length + 3) / 4 * 4;
            entry += 16;
        }
        BinaryPrimitives.WriteUInt32BigEndian(span[(headAt + 8)..], 0xB1B0AFBA - Sum(result));
        return result;

        static uint Sum(ReadOnlySpan<byte> b)
        {
            uint s = 0;
            for (var i = 0; i + 4 <= b.Length; i += 4) s += BinaryPrimitives.ReadUInt32BigEndian(b[i..]);
            return s;
        }
    }
}

using DocuMind.Core.Common;
using DocuMind.Core.Pdf;
using SkiaSharp;

namespace DocuMind.Tests;

public class PdfTests : TestBase
{
    private static PdfSource S(string p, string? pw = null) => new(p, pw);

    [Fact]
    public void Opens_and_reads_turkish_text()
    {
        var pdf = MakePdf("a.pdf", 2, "Çığ İğne ŞÖÜ");
        using var f = PdfFile.Open(pdf);
        Assert.Equal(2, f.PageCount);
        Assert.Contains("Çığ İğne ŞÖÜ 1", f.GetText(0));
        Assert.False(f.IsEncrypted);
        Assert.Equal(PdfRights.All, f.Rights);
    }

    [Fact]
    public void Renders_page_with_ink()
    {
        using var f = PdfFile.Open(MakePdf("a.pdf", 1));
        var r = f.Render(0, 1);
        Assert.Equal((595, 842), (r.Width, r.Height));
        Assert.Contains(Enumerable.Range(0, r.Bgra.Length / 4), i => r.Bgra[i * 4] < 100);
    }

    [Fact]
    public void Search_ignores_case_with_turkish_letters()
    {
        using var f = PdfFile.Open(MakePdf("a.pdf", 3, "IŞIK İZMİR"));
        Assert.Equal(3, f.Search("ışık").Count());
        Assert.Equal(3, f.Search("izmir").Count());
        Assert.Empty(f.Search("yok böyle"));
    }

    [Fact]
    public void Char_boxes_are_in_view_space_and_line_rects_merge()
    {
        using var f = PdfFile.Open(MakePdf("a.pdf", 1));
        var chars = f.GetChars(0);
        var rects = PdfFile.LineRects(chars.AsSpan(0, 7));
        var r = Assert.Single(rects);
        Assert.InRange(r.X, 60, 80);
        Assert.InRange(r.Y, 60, 110); // near the top of the page
        Assert.True(r.Width > 40);
    }

    [Fact]
    public void Merge_keeps_order()
    {
        var a = MakePdf("a.pdf", 2, "A");
        var b = MakePdf("b.pdf", 1, "B");
        PdfTools.Merge([S(b), S(a)], Out("m.pdf"));
        Assert.Equal(["B 1", "A 1", "A 2"], PageTexts(Out("m.pdf")));
    }

    [Fact] public void Merge_needs_two_files() => Assert.Throws<DocuMindException>(() => PdfTools.Merge([S(MakePdf("a.pdf", 1))], Out("m.pdf")));

    [Fact]
    public void Split_by_ranges()
    {
        var a = MakePdf("rapor.pdf", 6);
        var files = PdfTools.Split(S(a), PdfTools.ParseRanges("1-3, 5, 6-", 6), Out("çıktı"));
        Assert.Equal(3, files.Count);
        Assert.Equal(["Sayfa 1", "Sayfa 2", "Sayfa 3"], PageTexts(files[0]));
        Assert.Equal(["Sayfa 5"], PageTexts(files[1]));
        Assert.Equal("rapor - sayfa 1-3.pdf", Path.GetFileName(files[0]));
    }

    [Fact]
    public void Split_every_n()
        => Assert.Equal([2, 2, 1], PdfTools.EveryN(5, 2).Select(g => g.Count));

    [Theory]
    [InlineData("0-2")] [InlineData("9")] [InlineData("a")] [InlineData("")] [InlineData("1-2-3")]
    public void Bad_ranges_are_rejected(string text) => Assert.Throws<DocuMindException>(() => PdfTools.ParseRanges(text, 5));

    [Fact]
    public void Reverse_range_reverses_pages() => Assert.Equal([2, 1, 0], PdfTools.ParseRanges("3-1", 5)[0]);

    [Fact]
    public void Delete_rotate_and_reorder()
    {
        var a = MakePdf("a.pdf", 4);
        PdfTools.Reorganize(S(a), [new(0, 0), new(2, 90), new(3, 0)], Out("d.pdf"));
        Assert.Equal(["Sayfa 1", "Sayfa 3", "Sayfa 4"], PageTexts(Out("d.pdf")));
        using (var f = PdfFile.Open(Out("d.pdf")))
        {
            Assert.True(f.GetPageSize(1).Width > f.GetPageSize(1).Height);
            Assert.True(f.GetPageSize(0).Width < f.GetPageSize(0).Height);
        }
        PdfTools.Reorganize(S(a), [new(3, 0), new(0, 270)], Out("r.pdf"));
        Assert.Equal(["Sayfa 4", "Sayfa 1"], PageTexts(Out("r.pdf")));
        Assert.Equal(4, PageTexts(a).Count); // source untouched
    }

    [Fact] public void Cannot_delete_every_page() => Assert.Throws<DocuMindException>(() => PdfTools.Reorganize(S(MakePdf("a.pdf", 1)), [], Out("x.pdf")));

    [Theory]
    [InlineData(WatermarkPosition.Diagonal)] [InlineData(WatermarkPosition.Bottom)]
    public void Watermark_is_on_every_page(WatermarkPosition position)
    {
        var a = MakePdf("a.pdf", 2);
        PdfTools.Watermark(S(a), new WatermarkOptions("GİZLİ") { Position = position, Opacity = 0.4 }, Out("w.pdf"));
        foreach (var t in PageTexts(Out("w.pdf"))) Assert.Contains("GİZLİ", t);
    }

    [Theory]
    [InlineData(0)] [InlineData(90)] [InlineData(180)] [InlineData(270)]
    public void Stamp_lands_where_clicked_on_rotated_pages(int rotation)
    {
        var a = MakePdf("a.pdf", 1);
        PdfTools.Reorganize(S(a), [new(0, rotation)], Out("rot.pdf"));
        PdfTools.PlaceText(S(Out("rot.pdf")), 0, "DAMGA", 200, 300, 18, "#000000", Out("s.pdf"));
        using var f = PdfFile.Open(Out("s.pdf"));
        var chars = f.GetChars(0);
        var at = new string(chars.Select(c => c.Value).ToArray()).IndexOf("DAMGA", StringComparison.Ordinal);
        Assert.True(at >= 0);
        var box = chars[at].Box;
        Assert.InRange(box.X, 198, 206);
        Assert.InRange(box.Y, 298, 312);
        Assert.True(chars[at + 4].Box.X > box.X + 20); // reads left to right for the viewer
    }

    [Fact]
    public void Signature_image_is_placed()
    {
        var a = MakePdf("a.pdf", 1);
        using var bmp = new SKBitmap(200, 80);
        bmp.Erase(SKColors.Blue);
        PdfTools.PlaceImage(S(a), 0, SKImage.FromBitmap(bmp).Encode().ToArray(), new ViewRect(300, 600, 100, 40), Out("i.pdf"));
        using var f = PdfFile.Open(Out("i.pdf"));
        var r = f.Render(0, 1);
        var at = (620 * r.Width + 350) * 4;
        Assert.True(r.Bgra[at] > 200 && r.Bgra[at + 2] < 60); // blue
    }

    [Fact]
    public void Highlight_comment_and_note_round_trip()
    {
        var a = MakePdf("a.pdf", 1);
        List<ViewRect> lines;
        using (var f = PdfFile.Open(a)) lines = PdfFile.LineRects(f.GetChars(0).AsSpan(0, 7));
        PdfTools.AddHighlight(S(a), 0, lines, "Önemli yer: İĞÜ", "#F4CE4B", "Furkan", Out("h.pdf"));
        PdfTools.AddNote(S(Out("h.pdf")), 0, 400, 100, "Kontrol et", "Furkan", Out("n.pdf"));
        using (var f = PdfFile.Open(Out("n.pdf")))
        {
            var list = f.GetAnnotations();
            Assert.Equal(2, list.Count);
            Assert.Equal((PdfAnnotationKind.Highlight, "Önemli yer: İĞÜ"), (list[0].Kind, list[0].Text));
            Assert.Equal((PdfAnnotationKind.Note, "Kontrol et"), (list[1].Kind, list[1].Text));
            Assert.InRange(list[1].Bounds.X, 399, 401);
            Assert.InRange(list[1].Bounds.Y, 99, 101);
            // The highlight is visible: some yellow pixels appear over the text line.
            var r = f.Render(0, 1);
            var row = (int)(lines[0].Y + lines[0].Height / 2) * r.Width;
            Assert.Contains(Enumerable.Range((int)lines[0].X, (int)lines[0].Width), x => r.Bgra[(row + x) * 4] < 120 && r.Bgra[(row + x) * 4 + 2] > 200);
        }
        PdfTools.RemoveAnnotation(S(Out("n.pdf")), 0, 0, Out("k.pdf"));
        using var g = PdfFile.Open(Out("k.pdf"));
        Assert.Single(g.GetAnnotations());
    }

    [Fact]
    public void Password_protects_and_removes()
    {
        var a = MakePdf("a.pdf", 2);
        PdfTools.Protect(S(a), "gizli1", null, true, true, true, Out("p.pdf"));
        Assert.False(Assert.Throws<PasswordRequiredException>(() => PdfFile.Open(Out("p.pdf"))).WrongPassword);
        Assert.True(Assert.Throws<PasswordRequiredException>(() => PdfFile.Open(Out("p.pdf"), "yanlış")).WrongPassword);
        Assert.Equal(["Sayfa 1", "Sayfa 2"], PageTexts(Out("p.pdf"), "gizli1"));
        PdfTools.Unprotect(S(Out("p.pdf"), "gizli1"), Out("u.pdf"));
        Assert.Equal(2, PageTexts(Out("u.pdf")).Count);
        Assert.Throws<DocuMindException>(() => PdfTools.Unprotect(S(a), Out("x.pdf")));
    }

    [Fact]
    public void Owner_restrictions_are_respected()
    {
        var a = MakePdf("a.pdf", 1);
        PdfTools.Protect(S(a), "acma1", "sahip1", allowPrint: false, allowCopy: false, allowEdit: false, Out("p.pdf"));
        using (var f = PdfFile.Open(Out("p.pdf"), "acma1"))
        {
            Assert.True(f.IsRestricted);
            Assert.False(f.Rights.HasFlag(PdfRights.Print));
        }
        Assert.Throws<DocuMindException>(() => PdfTools.Unprotect(S(Out("p.pdf"), "acma1"), Out("u.pdf")));
        Assert.Throws<DocuMindException>(() => PdfTools.Watermark(S(Out("p.pdf"), "acma1"), new("X"), Out("u.pdf")));
        PdfTools.Unprotect(S(Out("p.pdf"), "sahip1"), Out("u.pdf"));
        Assert.True(File.Exists(Out("u.pdf")));
    }

    [Fact]
    public void Compress_shrinks_photos_and_keeps_text()
    {
        using var bmp = new SKBitmap(2400, 1800);
        var rnd = new Random(1);
        using (var c = new SKCanvas(bmp))
            for (var i = 0; i < 4000; i++)
            {
                using var p = new SKPaint { Color = new SKColor((uint)rnd.Next() | 0xFF000000) };
                c.DrawCircle(rnd.Next(2400), rnd.Next(1800), rnd.Next(10, 90), p);
            }
        Core.Documents.Images.Save(bmp, Out("foto.jpg"), 98);
        Core.Documents.Images.ToPdf([Out("foto.jpg")], Out("foto.pdf"));
        PdfTools.Merge([S(Out("foto.pdf")), S(MakePdf("t.pdf", 1))], Out("m.pdf"));
        var r = PdfCompressor.Compress(S(Out("m.pdf")), CompressionLevel.Strong, Out("c.pdf"));
        Assert.NotNull(r);
        Assert.True(r.SavedPercent > 50, $"{r.Before} → {r.After}");
        Assert.Equal(1, r.ImagesRecompressed);
        Assert.Contains("Sayfa 1", PageTexts(Out("c.pdf"))[1]);
        // A second pass finds nothing more to gain and does not write a file.
        Assert.Null(PdfCompressor.Compress(S(Out("c.pdf")), CompressionLevel.Light, Out("c2.pdf")));
        Assert.False(File.Exists(Out("c2.pdf")));
    }

    [Fact]
    public void Broken_empty_and_missing_files_give_clear_errors()
    {
        File.WriteAllText(Out("bozuk.pdf"), "bu bir pdf değil");
        File.WriteAllBytes(Out("bos.pdf"), []);
        var good = File.ReadAllBytes(MakePdf("a.pdf", 1));
        File.WriteAllBytes(Out("yarim.pdf"), good[..(good.Length / 8)]);
        foreach (var f in new[] { "bozuk.pdf", "bos.pdf", "yarim.pdf" }) Assert.Throws<DocuMindException>(() => PdfFile.Open(Out(f)));
        Assert.Contains("bulunamadı", ErrorText.Describe(Assert.Throws<FileNotFoundException>(() => PdfFile.Open(Out("yok.pdf")))));
    }

    [Fact]
    public void Large_document_opens_quickly()
    {
        var pdf = MakePdf("buyuk.pdf", 1500);
        var t = System.Diagnostics.Stopwatch.StartNew();
        using var f = PdfFile.Open(pdf);
        Assert.Equal(1500, f.PageCount);
        Assert.Contains("1499", f.GetText(1498));
        Assert.True(t.ElapsedMilliseconds < 3000);
    }

    [Fact]
    public void Output_can_replace_its_own_source()
    {
        var a = MakePdf("a.pdf", 2);
        PdfTools.Watermark(S(a), new("TASLAK"), a);
        Assert.Contains("TASLAK", PageTexts(a)[0]);
    }

    [Fact]
    public void Unwritable_output_folder_is_reported()
        => Assert.Throws<DocuMindException>(() => PdfTools.Watermark(S(MakePdf("a.pdf", 1)), new("X"), Path.Combine(Out("a.pdf"), "alt", "x.pdf")));
}

using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using DocuMind.Core.Sheets;
using DocuMind.Core.Slides;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace DocuMind.Tests;

public class WordTests : TestBase
{
    private static ParagraphBlock Find(RichDocument d, string text) => d.Blocks.OfType<ParagraphBlock>().First(p => p.PlainText.Contains(text));

    private static void AssertValid(string path)
    {
        using var w = WordprocessingDocument.Open(path, false);
        var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2016).Validate(w).Select(e => $"{e.Path?.XPath}: {e.Description}").ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Take(5)));
    }

    [Fact]
    public void Reads_structure_and_formatting()
    {
        var d = DocxReader.Read(Fixture("rapor.docx"));
        Assert.Equal(1, Find(d, "Giriş").Heading);
        var intro = Find(d, "Bu rapor");
        Assert.True(intro.Inlines.OfType<TextRun>().First(r => r.Text == "2026 yılı").Bold);
        Assert.Equal("#C0392B", intro.Inlines.OfType<TextRun>().First(r => r.Text == "özetler").Color);
        Assert.Equal(TextAlign.Center, Find(d, "Ortalanmış").Align);
        Assert.Equal(ListKind.Bullet, Find(d, "Süreç").List);
        Assert.Equal("2.", Find(d, "Uygula").ListLabel);
        var t = d.Blocks.OfType<TableBlock>().Single();
        Assert.Equal((4, 3, true), (t.Rows.Count, t.Rows[0].Cells.Count, t.Borders));
        Assert.Contains(d.Blocks.OfType<ParagraphBlock>(), p => p.Inlines.Any(i => i is ImageRun));
        Assert.Contains("Kuzey Yazılım", ((ParagraphBlock)d.Header[0]).PlainText);
        Assert.Contains(d.Footer.OfType<ParagraphBlock>().SelectMany(p => p.Inlines).OfType<TextRun>(), r => r.Field == "NUMPAGES");
    }

    [Fact]
    public void Saving_without_changes_keeps_the_body_identical()
    {
        DocxWriter.Save(Fixture("rapor.docx"), DocxReader.Read(Fixture("rapor.docx")), Out("a.docx"));
        using var x = WordprocessingDocument.Open(Fixture("rapor.docx"), false);
        using var y = WordprocessingDocument.Open(Out("a.docx"), false);
        Assert.Equal(x.MainDocumentPart!.Document!.Body!.OuterXml, y.MainDocumentPart!.Document!.Body!.OuterXml);
    }

    [Fact]
    public void Edits_only_touch_changed_paragraphs()
    {
        var d = DocxReader.Read(Fixture("rapor.docx"));
        var p = Find(d, "Proje 31.12.2026");
        p.Inlines.Clear();
        p.Inlines.Add(new TextRun("Güncellendi: ") { Bold = true });
        p.Inlines.Add(new TextRun("yeni metin\tsekme"));
        d.Blocks.Insert(2, ParagraphBlock.Of("Araya eklendi"));
        d.Blocks.Remove(Find(d, "Eğitim programı"));
        ((ParagraphBlock)d.Blocks.OfType<TableBlock>().Single().Rows[1].Cells[1].Blocks[0]).Inlines[0] = new TextRun("999.999");
        var b = ParagraphBlock.Of("Yeni madde");
        b.List = ListKind.Bullet;
        d.Blocks.Add(b);
        DocxWriter.Save(Fixture("rapor.docx"), d, Out("b.docx"));
        AssertValid(Out("b.docx"));

        var r = DocxReader.Read(Out("b.docx"));
        Assert.True(Find(r, "Güncellendi").Inlines.OfType<TextRun>().First().Bold);
        Assert.Contains("yeni metin\tsekme", Find(r, "Güncellendi").PlainText);
        Assert.Equal("Araya eklendi", ((ParagraphBlock)r.Blocks[2]).PlainText);
        Assert.DoesNotContain("Eğitim programı", r.ToPlainText());
        Assert.Contains("999.999", r.ToPlainText());
        Assert.Equal(ListKind.Bullet, Find(r, "Yeni madde").List);
        Assert.Contains(r.Blocks.OfType<ParagraphBlock>(), x => x.Inlines.Any(i => i is ImageRun)); // picture survived
        Assert.Contains("Kuzey Yazılım", ((ParagraphBlock)r.Header[0]).PlainText);
    }

    [Fact]
    public void Image_paragraph_survives_text_change()
    {
        var d = DocxReader.Read(Fixture("rapor.docx"));
        var p = d.Blocks.OfType<ParagraphBlock>().First(x => x.Inlines.Any(i => i is ImageRun));
        p.Inlines.Add(new TextRun(" açıklama"));
        DocxWriter.Save(Fixture("rapor.docx"), d, Out("i.docx"));
        AssertValid(Out("i.docx"));
        Assert.Contains(DocxReader.Read(Out("i.docx")).Blocks.OfType<ParagraphBlock>(), x => x.Inlines.Any(i => i is ImageRun) && x.PlainText.Contains("açıklama"));
    }

    [Fact]
    public void Table_rows_can_be_added_and_removed()
    {
        var d = DocxReader.Read(Fixture("rapor.docx"));
        var t = d.Blocks.OfType<TableBlock>().Single();
        t.Rows.RemoveAt(2);
        var row = new TableRow();
        foreach (var s in new[] { "4. Çeyrek", "1", "2" }) row.Cells.Add(new TableCell { Blocks = { ParagraphBlock.Of(s) } });
        t.Rows.Add(row);
        DocxWriter.Save(Fixture("rapor.docx"), d, Out("t.docx"));
        AssertValid(Out("t.docx"));
        var r = DocxReader.Read(Out("t.docx")).Blocks.OfType<TableBlock>().Single();
        Assert.Equal(["Çeyrek", "1. Çeyrek", "3. Çeyrek", "4. Çeyrek"], r.Rows.Select(x => ((ParagraphBlock)x.Cells[0].Blocks[0]).PlainText));
    }

    [Fact]
    public void New_document_is_valid()
    {
        var d = Importers.FromMarkdown(File.ReadAllText(Fixture("notlar.md")));
        DocxWriter.CreateNew(d, Out("n.docx"));
        AssertValid(Out("n.docx"));
        var r = DocxReader.Read(Out("n.docx"));
        Assert.Equal(1, Find(r, "Proje Notları").Heading);
        Assert.Contains("Işık", r.ToPlainText());
    }

    [Fact]
    public void Broken_and_encrypted_files_are_reported()
    {
        File.WriteAllText(Out("x.docx"), "değil");
        Assert.Contains("bozuk", Assert.Throws<DocuMindException>(() => DocxReader.Read(Out("x.docx"))).Message);
        File.Copy(Fixture("rapor.doc"), Out("y.docx")); // OLE container, like an encrypted package
        Assert.Contains("parola", Assert.Throws<DocuMindException>(() => DocxReader.Read(Out("y.docx"))).Message);
    }

    [Fact]
    public void Legacy_doc_opens_with_builtin_translator()
    {
        var copy = LegacyOffice.Modernize(Fixture("rapor.doc"));
        var text = DocxReader.Read(copy).ToPlainText();
        Assert.Contains("ığüşöç İĞÜŞÖÇ", text);
        Assert.Contains("145.250", text);
    }
}

public class SheetTests : TestBase
{
    [Theory]
    [InlineData("satis.xlsx")] [InlineData("satis.xls")]
    public void Reads_formats_and_formulas(string file)
    {
        using var b = SheetBook.Open(Fixture(file));
        Assert.Equal(["Satışlar", "Notlar"], b.SheetNames);
        Assert.Equal("546,00", b.Display(0, 1, 3));
        Assert.Equal("=B2*C2", b.Raw(0, 1, 3));
        Assert.Equal("02.03.2026", b.Display(0, 1, 4));
        Assert.True(b.Look(0, 0, 0).Bold);
        Assert.Equal("#1F4E79", b.Look(0, 0, 0).Fill);
        Assert.True(b.IsNumber(0, 1, 1));
        Assert.Contains(b.Merges(0), m => m is { FirstRow: 4, LastColumn: 2 });
    }

    [Theory]
    [InlineData("satis.xlsx")] [InlineData("satis.xls")]
    public void Edits_recalculate_and_persist(string file)
    {
        var path = Out(file);
        using (var b = SheetBook.Open(Fixture(file)))
        {
            b.SetValue(0, 1, 1, "100");
            Assert.Equal("4.550,00", b.Display(0, 1, 3));
            b.SetValue(0, 6, 0, "0532 111");
            b.SetValue(0, 7, 0, "=MAX(B2:B4)");
            b.SetValue(0, 8, 0, "1.234,5");
            b.Format(0, [(6, 0)], bold: true, fill: "#FFFF00");
            Assert.True(b.IsModified);
            b.Save(path);
            Assert.False(b.IsModified);
        }
        using var r = SheetBook.Open(path);
        Assert.Equal("100", r.Display(0, 1, 1));
        Assert.Equal("0532 111", r.Display(0, 6, 0));
        Assert.True(r.Look(0, 6, 0).Bold);
        Assert.Equal("#FFFF00", r.Look(0, 6, 0).Fill);
        Assert.Equal("100", r.Display(0, 7, 0));
        Assert.Equal("1234,5", r.Raw(0, 8, 0));
    }

    [Fact]
    public void Charts_and_pictures_survive_saving()
    {
        using (var b = SheetBook.Open(Fixture("satis.xlsx")))
        {
            b.SetValue(0, 1, 0, "Ajanda");
            b.Save(Out("c.xlsx"));
        }
        using var z = System.IO.Compression.ZipFile.OpenRead(Out("c.xlsx"));
        Assert.Contains(z.Entries, e => e.FullName.Contains("charts/chart"));
        Assert.Contains(z.Entries, e => e.FullName.Contains("media/"));
    }

    [Fact]
    public void Bad_formula_is_rejected_without_change()
    {
        using var b = SheetBook.Open(Fixture("satis.xlsx"));
        Assert.Throws<DocuMindException>(() => b.SetValue(0, 1, 1, "=TOPLA(("));
        Assert.Equal("12", b.Raw(0, 1, 1));
    }

    [Fact]
    public void Csv_keeps_encoding_separator_and_codes()
    {
        using (var b = SheetBook.Open(Fixture("liste.csv")))
        {
            Assert.Equal("Çiğdem", b.Display(0, 1, 0));
            Assert.Equal("00123", b.Display(0, 1, 1));
            Assert.Equal("Şen; Işık", b.Display(0, 2, 0));
            b.SetValue(0, 1, 2, "99,5");
            b.Save(Out("l.csv"));
            b.Save(Out("l.xlsx"));
        }
        Assert.Equal(1254, TextFiles.Read(Out("l.csv")).Encoding.CodePage);
        Assert.Contains("\"Şen; Işık\";00456;80", TextFiles.Read(Out("l.csv")).Text);
        using var x = SheetBook.Open(Out("l.xlsx"));
        Assert.True(x.IsNumber(0, 1, 2));
        Assert.False(x.IsNumber(0, 1, 1));
    }

    [Theory]
    [InlineData("1250,75", false, 1250.75)] [InlineData("1250.75", true, 1250.75)] [InlineData("-3", false, -3.0)]
    [InlineData("00123", false, null)] [InlineData("12.03.2026", false, null)] [InlineData("1,250", true, null)] [InlineData("", false, null)]
    public void Csv_numbers(string text, bool comma, double? expected) => Assert.Equal(expected, SheetBook.ParseCsvNumber(text, comma));

    [Fact]
    public void Broken_workbook_is_reported()
    {
        File.WriteAllText(Out("x.xlsx"), "PK bozuk içerik");
        Assert.Throws<DocuMindException>(() => SheetBook.Open(Out("x.xlsx")));
    }
}

public class SlideTests : TestBase
{
    [Fact]
    public void Reads_texts_and_notes()
    {
        using var d = SlideDeck.Open(Fixture("sunu.pptx"));
        Assert.Equal(3, d.SlideCount);
        Assert.Equal("Ürün Lansmanı", d.GetTexts(0)[0].Text);
        Assert.Contains("Açılış", d.GetNotes(0));
        Assert.Contains("Reklam bütçesi", d.ToPlainText());
        Assert.Contains("Şubat", d.ToPlainText());
    }

    [Fact]
    public void Renders_something_on_every_slide()
    {
        using var d = SlideDeck.Open(Fixture("sunu.pptx"));
        for (var i = 0; i < 3; i++)
        {
            var r = d.Render(i, 640);
            Assert.Equal((640, 480), (r.Width, r.Height));
            Assert.Contains(Enumerable.Range(0, r.Bgra.Length / 4), k => r.Bgra[k * 4 + 1] < 120);
        }
    }

    [Fact]
    public void Edit_delete_move_and_save()
    {
        using (var d = SlideDeck.Open(Fixture("sunu.pptx")))
        {
            var box = d.GetTexts(1)[1];
            d.SetText(1, box.ShapeId, "Yeni müşteri sayısını artır\nDeğişti\nDestek\nDördüncü");
            d.Move(2, 0);
            d.Delete(1);
            d.Save(Out("s.pptx"));
        }
        using (var v = PresentationDocument.Open(Out("s.pptx"), false))
        {
            static IEnumerable<string> Errors(PresentationDocument p) => new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2016).Validate(p).Select(e => e.Description);
            using var source = PresentationDocument.Open(Fixture("sunu.pptx"), false);
            var errors = Errors(v).Except(Errors(source)).ToList(); // the generator of the sample leaves a few of its own
            Assert.True(errors.Count == 0, string.Join("\n", errors));
        }
        using var r = SlideDeck.Open(Out("s.pptx"));
        Assert.Equal(2, r.SlideCount);
        Assert.Equal("Şekiller ve tablo", r.GetTexts(0)[0].Text);
        Assert.Contains("Dördüncü", r.GetTexts(1)[1].Text);
    }

    [Fact]
    public void Last_slide_cannot_be_deleted()
    {
        using var d = SlideDeck.Open(Fixture("sunu.pptx"));
        d.Delete(0);
        d.Delete(0);
        Assert.Throws<DocuMindException>(() => d.Delete(0));
    }

    [Fact]
    public void Legacy_ppt_opens_with_builtin_reader()
    {
        using var d = SlideDeck.Open(LegacyOffice.Modernize(Fixture("sunu.ppt")));
        Assert.Equal(3, d.SlideCount);
        Assert.Equal("Ürün Lansmanı", d.GetTexts(0)[0].Text);
        Assert.Contains("Reklam bütçesi", d.GetTexts(1)[1].Text);
        Assert.Contains("120", d.ToPlainText());
    }
}

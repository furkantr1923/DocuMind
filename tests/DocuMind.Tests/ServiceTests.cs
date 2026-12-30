using System.Net;
using System.Text;
using DocuMind.Core.Ai;
using DocuMind.Core.Archives;
using DocuMind.Core.Common;
using DocuMind.Core.Conversion;
using DocuMind.Core.Data;
using DocuMind.Core.Documents;
using DocuMind.Core.Files;
using DocuMind.Core.Ocr;
using DocuMind.Core.Pdf;
using Microsoft.Data.Sqlite;

namespace DocuMind.Tests;

public class ConversionTests : TestBase
{
    [Theory]
    [InlineData("rapor.docx", "145.250")] [InlineData("rapor.doc", "145.250")] [InlineData("satis.xlsx", "546,00")] [InlineData("satis.xls", "546,00")]
    [InlineData("sunu.pptx", "Hedefler")] [InlineData("sunu.ppt", "Hedefler")] [InlineData("liste.csv", "Çiğdem")] [InlineData("notlar.md", "Alıntı satırı")] [InlineData("sayfa.html", "Başlık İğne")]
    public void Builtin_pdf_contains_the_text(string file, string expected)
    {
        var r = new Converter(NoEngines).Convert(Fixture(file), ".pdf", Dir);
        Assert.Equal("Yerleşik motor", r.Engine);
        Assert.Contains(expected, string.Join("\n", PageTexts(Assert.Single(r.Outputs))));
    }

    [Fact]
    public void Header_footer_and_page_numbers_are_printed()
    {
        var pages = PageTexts(new Converter(NoEngines).Convert(Fixture("rapor.docx"), ".pdf", Dir).Outputs[0]);
        Assert.True(pages.Count >= 2);
        Assert.Contains("Kuzey Yazılım", pages[1]);
        Assert.Contains($"Sayfa 2 / {pages.Count}", pages[1]);
    }

    [Fact]
    public void Embedded_fonts_are_subset_and_text_survives()
    {
        var pdf = new Converter(NoEngines).Convert(Fixture("rapor.docx"), ".pdf", Dir).Outputs[0];
        Assert.True(new FileInfo(pdf).Length < 200_000, $"{new FileInfo(pdf).Length} bytes, fonts: {FontSizes(pdf)}");
        Assert.Contains("ığüşöç İĞÜŞÖÇ", PageTexts(pdf)[0]);
        PdfTools.Watermark(new(pdf), new("ÖRNEK İŞ"), Out("w.pdf"));
        Assert.True(new FileInfo(Out("w.pdf")).Length < 260_000);
        // The outlines are still there: OCR can read the rendered page.
        Assert.Contains("Yıllık Faaliyet Raporu", OcrEngine.Recognize(pdf, pages: [0]).Text);
    }

    private static string FontSizes(string pdf)
    {
        using var doc = PdfSharp.Pdf.IO.PdfReader.Open(pdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        return string.Join(", ", doc.Internals.GetAllObjects().OfType<PdfSharp.Pdf.PdfDictionary>().Where(d => d.Elements.GetName("/Type") == "/FontDescriptor")
            .Select(d => $"{d.Elements.GetName("/FontName")} {(d.Elements.GetDictionary("/FontFile2")?.Stream?.Value.Length ?? -1)}"));
    }

    [Fact]
    public void Every_advertised_conversion_works()
    {
        var c = new Converter(NoEngines);
        var pdf = MakePdf("kaynak.pdf", 2);
        var files = new[] { "rapor.docx", "rapor.doc", "satis.xlsx", "satis.xls", "sunu.pptx", "sunu.ppt", "liste.csv", "notlar.md", "sayfa.html", "ocr-tr.png", "ocr-tr.jpg", "ocr-tr.webp" }.Select(Fixture).Append(pdf);
        var n = 0;
        foreach (var f in files)
            foreach (var t in Converter.TargetsFor(f))
            {
                var r = c.Convert(f, t.Extension, Path.Combine(Dir, (n++).ToString()));
                Assert.NotEmpty(r.Outputs);
                Assert.All(r.Outputs, o => Assert.True(new FileInfo(o).Length > 0));
            }
        Assert.True(n > 30, $"{n} conversions");
    }

    [Fact]
    public void Images_become_one_pdf_page_each()
    {
        Images.ToPdf([Fixture("ocr-tr.png"), Fixture("ocr-tr.webp")], Out("i.pdf"));
        Assert.Equal(2, PageTexts(Out("i.pdf")).Count);
    }

    [Fact]
    public void Existing_output_is_never_replaced()
    {
        var c = new Converter(NoEngines);
        var a = c.Convert(Fixture("notlar.md"), ".pdf", Dir).Outputs[0];
        var b = c.Convert(Fixture("notlar.md"), ".pdf", Dir).Outputs[0];
        Assert.NotEqual(a, b);
        Assert.EndsWith("(2).pdf", b);
    }

    [Fact]
    public void Unsupported_and_scanned_inputs_are_explained()
    {
        var c = new Converter(NoEngines);
        Assert.Throws<DocuMindException>(() => c.Convert(Fixture("arsiv.zip"), ".pdf", Dir));
        Images.ToPdf([Fixture("ocr-tr.png")], Out("tarama.pdf"));
        Assert.Contains("OCR", Assert.Throws<DocuMindException>(() => c.Convert(Out("tarama.pdf"), ".txt", Dir)).Message);
        Assert.Throws<FileNotFoundException>(() => c.Convert(Out("yok.docx"), ".pdf", Dir));
    }

    [EngineFact(office: true)]
    public void LibreOffice_is_used_when_installed()
        => Assert.Equal("LibreOffice", new Converter(new ExternalEngines()).Convert(Fixture("rapor.docx"), ".pdf", Dir).Engine);

    [EngineFact(browser: true)]
    public void Browser_prints_html_when_installed()
    {
        var r = new Converter(new ExternalEngines()).Convert(Fixture("sayfa.html"), ".pdf", Dir);
        Assert.Equal("Tarayıcı motoru", r.Engine);
        Assert.Contains("Başlık İğne", PageTexts(r.Outputs[0])[0]);
    }

    [Fact]
    public void Html_scripts_are_ignored()
        => Assert.DoesNotContain("alert", Importers.FromHtml(File.ReadAllText(Fixture("sayfa.html"))).ToPlainText());

    [Fact]
    public void Text_encoding_round_trip()
    {
        File.WriteAllBytes(Out("a.txt"), [.. Encoding.Latin1.GetBytes("\u00FD\u00DD\u00F0")]); // "ıİğ" in windows-1254
        var t = TextFiles.Read(Out("a.txt"));
        Assert.Equal("ıİğ", t.Text);
        TextFiles.Write(Out("a.txt"), t.Text + "ş", t);
        Assert.Equal(4, new FileInfo(Out("a.txt")).Length);
        TextFiles.Write(Out("a.txt"), "日本", t); // not representable → UTF-8 instead of data loss
        Assert.Equal("日本", TextFiles.Read(Out("a.txt")).Text);
        File.WriteAllBytes(Out("b.txt"), new byte[100]);
        Assert.Throws<DocuMindException>(() => TextFiles.Read(Out("b.txt")));
    }
}

/// <summary>Runs only where the optional program is installed.</summary>
public sealed class EngineFactAttribute : FactAttribute
{
    public EngineFactAttribute(bool office = false, bool browser = false)
    {
        var e = new ExternalEngines();
        if (office && (e.LibreOffice is null || e.HasOffice(".docx"))) Skip = "LibreOffice kurulu değil.";
        if (browser && (e.Browser is null || !OperatingSystem.IsWindows())) Skip = "Edge/Chrome ile yazdırma yalnızca Windows'ta denenir.";
        if (browser && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") Skip = "GitHub sunucusunda Edge ve Chrome PDF yazdırmayı bitirmiyor.";
    }
}

public class ArchiveTests : TestBase
{
    [Theory]
    [InlineData("arsiv.zip")] [InlineData("arsiv.rar")]
    public void Lists_and_extracts(string file)
    {
        var items = ArchiveFile.List(Fixture(file));
        Assert.Contains(items, i => i.Path == "alt/iç dosya.txt" && i.Size > 0);
        var r = ArchiveFile.Extract(Fixture(file), Dir);
        Assert.Equal(2, r.Files);
        Assert.Contains("Işık", File.ReadAllText(Out("bilgi.txt")));
        Assert.Equal(1, ArchiveFile.Extract(Fixture(file), Out("tek"), ["alt"]).Files);
        Assert.False(File.Exists(Path.Combine(Out("tek"), "bilgi.txt")));
    }

    [Theory]
    [InlineData("sifreli.zip")] [InlineData("sifreli.rar")]
    public void Password(string file)
    {
        Assert.Throws<PasswordRequiredException>(() => ArchiveFile.Extract(Fixture(file), Dir));
        Assert.Throws<PasswordRequiredException>(() => ArchiveFile.Extract(Fixture(file), Dir, password: "yanlis"));
        Assert.Equal(1, ArchiveFile.Extract(Fixture(file), Dir, password: "gizli").Files);
    }

    [Fact]
    public void Zip_slip_is_blocked()
    {
        var r = ArchiveFile.Extract(Fixture("kotu.zip"), Path.Combine(Dir, "a", "b"));
        Assert.Equal(1, r.Files);
        Assert.Single(r.Skipped);
        Assert.False(File.Exists(Out("disari.txt")));
    }

    [Theory]
    [InlineData("../x")] [InlineData("a/../../x")] [InlineData("/etc/x")] [InlineData("C:\\x")] [InlineData("a\\..\\..\\x")] [InlineData("dosya.txt:gizli")]
    public void Dangerous_paths(string path) => Assert.Throws<DocuMindException>(() => SafePaths.ResolveInside(Dir, path));

    [Fact]
    public void Broken_archive()
    {
        File.WriteAllText(Out("x.zip"), "arşiv değil");
        Assert.Throws<DocuMindException>(() => ArchiveFile.List(Out("x.zip")));
    }
}

public class OcrTests : TestBase
{
    [Theory]
    [InlineData("ocr-tr.png")] [InlineData("ocr-tr.jpg")] [InlineData("ocr-tr.webp")]
    public void Reads_turkish(string file)
    {
        var r = OcrEngine.Recognize(Fixture(file));
        Assert.Contains("Toplantı Tutanağı", r.Text);
        Assert.Contains("15 Mart 2026", r.Text);
        Assert.Contains("bütçesi onaylandı", r.Text);
        Assert.True(r.Confidence > 70);
    }

    [Fact]
    public void Reads_scanned_pdf_pages()
    {
        Images.ToPdf([Fixture("ocr-tr.png"), Fixture("ocr-tr.jpg")], Out("t.pdf"));
        var r = OcrEngine.Recognize(Out("t.pdf"), pages: [1]);
        Assert.Equal(1, Assert.Single(r.Pages).Page);
        Assert.Contains("Tutanağı", r.Text);
    }

    [Fact]
    public void Languages_and_errors()
    {
        Assert.Equal(["tur", "eng"], OcrEngine.Languages().Select(l => l.Code).Take(2));
        Assert.Throws<DocuMindException>(() => OcrEngine.Recognize(Fixture("ocr-tr.png"), "xyz"));
        Assert.Throws<DocuMindException>(() => OcrEngine.Recognize(Fixture("rapor.docx")));
        File.WriteAllText(Out("x.png"), "görsel değil");
        Assert.Throws<DocuMindException>(() => OcrEngine.Recognize(Out("x.png")));
    }
}

public class StoreTests : TestBase
{
    private sealed class Reverser : ISecretProtector
    {
        public string Protect(string p) => new(p.Reverse().ToArray());
        public string? Unprotect(string c) => Protect(c);
    }

    private UserStore Open() => new(new Database(Out("d.db")), new Reverser());

    [Fact]
    public void Settings_survive_a_restart()
    {
        var s = Open();
        s.OutputFolder = Dir;
        s.StartPage = StartPage.MyDocuments;
        s.PdfZoom = 1.25;
        s.Animations = false;
        s.SetAiKey("gemini", "anahtar-123");
        s.SetAiModel("gemini", "m1");
        var r = Open();
        Assert.Equal((Dir, StartPage.MyDocuments, 1.25, false, "anahtar-123", "m1"), (r.OutputFolder, r.StartPage, r.PdfZoom, r.Animations, r.AiKey("gemini"), r.AiModel("gemini")));
        Assert.DoesNotContain("anahtar-123", Encoding.UTF8.GetString(File.ReadAllBytes(Out("d.db")))); // never in plain text
    }

    [Fact]
    public void Recents_are_ordered_unique_and_optional()
    {
        var s = Open();
        s.AddRecent(Out("a.pdf"));
        s.AddRecent(Out("b.pdf"));
        s.AddRecent(Out("a.pdf"));
        Assert.Equal([Out("a.pdf"), Out("b.pdf")], s.Recents().Select(r => r.Path));
        s.KeepRecents = false;
        s.AddRecent(Out("c.pdf"));
        Assert.Equal(2, s.Recents().Count);
        s.ClearRecents();
        Assert.Empty(s.Recents());
    }

    [Fact]
    public void Favorites_follow_renames()
    {
        var s = Open();
        Assert.True(s.ToggleFavorite(Path.Combine(Dir, "eski", "x.pdf")));
        s.PathChanged(Path.Combine(Dir, "eski"), Path.Combine(Dir, "yeni"));
        Assert.True(s.IsFavorite(Path.Combine(Dir, "yeni", "x.pdf")));
        s.PathChanged(Path.Combine(Dir, "yeni"), null);
        Assert.Empty(s.Favorites());
    }

    [Fact]
    public void Old_databases_are_migrated()
    {
        using (var c = new SqliteConnection($"Data Source={Out("d.db")};Pooling=false"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE recents (path TEXT PRIMARY KEY COLLATE NOCASE, opened_at INTEGER NOT NULL);
                CREATE TABLE favorites (path TEXT PRIMARY KEY COLLATE NOCASE, is_folder INTEGER NOT NULL, added_at INTEGER NOT NULL);
                INSERT INTO settings VALUES('ui.animations','0'); PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }
        var db = new Database(Out("d.db"));
        Assert.Equal(Database.LatestVersion, db.Version);
        Assert.False(new UserStore(db, new Reverser()).Animations);
    }

    [Fact]
    public void Corrupt_database_is_set_aside()
    {
        File.WriteAllText(Out("d.db"), new string('x', 5000));
        Assert.True(Open().Animations);
        Assert.Single(Directory.GetFiles(Dir, "d.db*bozuk*"));
    }
}

public class FileTests : TestBase
{
    [Fact]
    public void Copy_move_rename_never_overwrite()
    {
        File.WriteAllText(Out("a.txt"), "1");
        var folder = FileManager.CreateFolder(Dir, "Klasör");
        Assert.Throws<DocuMindException>(() => FileManager.CreateFolder(Dir, "Klasör"));
        FileManager.Copy(Out("a.txt"), folder);
        Assert.EndsWith("a (2).txt", FileManager.Copy(Out("a.txt"), folder));
        Assert.EndsWith("a (3).txt", FileManager.Move(Out("a.txt"), folder));
        Assert.False(File.Exists(Out("a.txt")));
        Assert.Throws<DocuMindException>(() => FileManager.Rename(Path.Combine(folder, "a.txt"), "a (2).txt"));
        Assert.EndsWith("ş.txt", FileManager.Rename(Path.Combine(folder, "a.txt"), "ş.txt"));
        Assert.Throws<DocuMindException>(() => FileManager.Copy(folder, folder));
        Assert.Throws<DocuMindException>(() => FileManager.Move(Dir, folder));
    }

    [Theory]
    [InlineData("a/b")] [InlineData("con")] [InlineData("nokta.")] [InlineData(" ")] [InlineData("a?b")]
    public void Bad_names(string name) => Assert.NotNull(SafePaths.ValidateName(name));

    [Fact]
    public void Search_by_name_extension_and_category()
    {
        Directory.CreateDirectory(Out("alt"));
        foreach (var f in new[] { "IŞIK raporu.pdf", "alt/ışık tablosu.xlsx", "diğer.txt" }) File.WriteAllText(Out(f), "");
        Assert.Equal(2, FileManager.Search(Dir, "ışık").Count());
        Assert.Single(FileManager.Search(Dir, "ışık .pdf"));
        Assert.Single(FileManager.Search(Dir, "", FileCategory.Excel));
        Assert.Empty(FileManager.Search(Dir, ""));
        Assert.Equal(3, FileManager.List(Dir).Count); // two files and a folder
    }

    [Fact]
    public void Working_copy_cleanup_never_touches_user_files()
    {
        File.WriteAllText(Out("belge.pdf"), "x");
        TempFiles.DeleteWorkingCopy(Out("belge.pdf"));
        TempFiles.DeleteWorkingCopy(TempFiles.Session);
        TempFiles.DeleteWorkingCopy(Path.Combine(TempFiles.Session, "..", "..", "documind.db"));
        Assert.True(File.Exists(Out("belge.pdf")));
        Assert.True(Directory.Exists(TempFiles.Session));
        var copy = TempFiles.NewFile(".pdf");
        File.WriteAllText(copy, "x");
        TempFiles.DeleteWorkingCopy(copy);
        Assert.False(File.Exists(copy));
    }

    [Fact]
    public void Failed_write_keeps_the_old_file()
    {
        File.WriteAllText(Out("a.txt"), "eski");
        Assert.Throws<InvalidOperationException>(() => SafePaths.WriteAtomically(Out("a.txt"), t => { File.WriteAllText(t, "yarım"); throw new InvalidOperationException(); }));
        Assert.Equal("eski", File.ReadAllText(Out("a.txt")));
        Assert.Single(Directory.GetFiles(Dir));
    }
}

public class AiTests : TestBase
{
    private sealed class Fake(params Func<HttpRequestMessage, string, HttpResponseMessage>[] replies) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            Calls.Add((r, body));
            return replies[Math.Min(Calls.Count, replies.Length) - 1](r, body);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private static IAiProvider Get(HttpMessageHandler h, string id) => AiProviders.Create(new HttpClient(h)).First(p => p.Info.Id == id);
    private static AiSettings For(IAiProvider p, string? key = "k") => new(key, p.Info.DefaultModel, p.Info.DefaultEndpoint);
    private const string Text = "Bu belge, 2026 yılı bütçe görüşmelerinin sonuçlarını ve alınan kararları anlatmaktadır.";

    [Fact]
    public async Task Gemini_request_and_answer()
    {
        var h = new Fake((_, _) => Json("""{"candidates":[{"content":{"parts":[{"text":"düşünce","thought":true},{"text":"Özet metni"}]}}]}"""));
        var p = Get(h, "gemini");
        var r = await new Summarizer().SummarizeAsync(Text, SummaryKind.Short, p, For(p));
        Assert.Equal("Özet metni", r.Markdown);
        var (req, body) = Assert.Single(h.Calls);
        Assert.DoesNotContain("k", req.RequestUri!.Query);
        Assert.Equal("k", req.Headers.GetValues("x-goog-api-key").Single());
        Assert.Contains("belge", body);
    }

    [Fact]
    public async Task Long_documents_are_split_and_combined()
    {
        var h = new Fake((_, _) => Json("""{"choices":[{"message":{"content":"<think>x</think>not"}}]}"""));
        var p = Get(h, "groq");
        var r = await new Summarizer().SummarizeAsync(string.Join("\n\n", Enumerable.Repeat(Text, 400)), SummaryKind.Structured, p, For(p));
        Assert.Equal(("not", 4), (r.Markdown, r.Requests));
        Assert.Equal("Bearer", h.Calls[0].Request.Headers.Authorization!.Scheme);
    }

    [Fact]
    public async Task Rate_limit_waits_then_retries()
    {
        var h = new Fake((_, _) =>
        {
            var m = Json("{}", HttpStatusCode.TooManyRequests);
            m.Headers.RetryAfter = new(TimeSpan.FromSeconds(5));
            return m;
        }, (_, _) => Json("""{"choices":[{"message":{"content":"tamam"}}]}"""));
        var waited = TimeSpan.Zero;
        var p = Get(h, "openrouter");
        var r = await new Summarizer((t, _) => { waited = t; return Task.CompletedTask; }).SummarizeAsync(Text, SummaryKind.Topics, p, For(p));
        Assert.Equal("tamam", r.Markdown);
        Assert.Equal(6, waited.TotalSeconds);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "anahtar")] [InlineData(HttpStatusCode.NotFound, "model")] [InlineData(HttpStatusCode.PaymentRequired, "ücret")] [InlineData(HttpStatusCode.BadGateway, "hizmet")]
    public async Task Errors_are_explained(HttpStatusCode code, string word)
    {
        var p = Get(new Fake((_, _) => Json("""{"error":{"message":"x"}}""", code)), "groq");
        var e = await Assert.ThrowsAsync<DocuMindException>(() => new Summarizer().SummarizeAsync(Text, SummaryKind.Short, p, For(p)));
        Assert.Contains(word, e.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task No_key_no_network_no_fake_answer()
    {
        var h = new Fake((_, _) => throw new HttpRequestException());
        var p = Get(h, "gemini");
        Assert.Contains("anahtar", (await Assert.ThrowsAsync<DocuMindException>(() => p.CompleteAsync("", "", For(p, null), default))).Message);
        Assert.Empty(h.Calls);
        Assert.Contains("İnternet", (await Assert.ThrowsAsync<DocuMindException>(() => p.CompleteAsync("", "", For(p), default))).Message);
        await Assert.ThrowsAsync<DocuMindException>(() => p.CompleteAsync("", "", new AiSettings("k", "m", "http://uzak.example/v1"), default)); // plain http only on this computer
    }

    [Fact]
    public async Task Only_free_openrouter_models_are_listed()
    {
        var p = Get(new Fake((_, _) => Json("""{"data":[{"id":"a/b:free"},{"id":"pahali/model"}]}""")), "openrouter");
        Assert.Equal(["openrouter/free", "a/b:free"], await p.ListModelsAsync(For(p), default));
    }

    [Fact]
    public void Offline_digest_quotes_the_document()
    {
        var text = DocumentText.Extract(Fixture("rapor.docx"), engines: NoEngines);
        var d = OfflineDigest.Create(text);
        Assert.Contains("31.12.2026", d);
        Assert.Contains("426.150 TL", d);
        foreach (var line in d.Split("## Sık")[0].Split('\n').Where(l => l.StartsWith("- "))) Assert.Contains(line[2..].Trim(), text);
    }

    [Fact]
    public void Splitting_loses_nothing()
    {
        var text = string.Join(" ", Enumerable.Range(0, 5000));
        Assert.Equal(text, string.Join(" ", Summarizer.Split(text, 777)));
    }
}

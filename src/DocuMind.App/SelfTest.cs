using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DocuMind.App.Pages;
using DocuMind.App.Services;
using DocuMind.App.Viewers;
using DocuMind.Core.Common;
using DocuMind.Core.Pdf;

namespace DocuMind.App;

/// <summary>
/// Diagnostic run of the real window: <c>DocuMind.exe --self-test &lt;output folder&gt; &lt;sample folder&gt;</c>.
/// Visits every page, opens every sample, edits and saves copies, and writes a report with screenshots.
/// </summary>
internal sealed class SelfTest(MainWindow window, string output, string samples)
{
    private readonly StringBuilder _report = new();
    private int _failed, _shot;

    public async Task RunAsync()
    {
        Directory.CreateDirectory(output);
        Hub.Store.OutputFolder = Path.Combine(output, "files");
        Directory.CreateDirectory(Hub.Store.OutputFolder);
        await Idle(800);
        var originals = Fingerprints();
        Step("Başlangıç belleği", () => $"{Environment.WorkingSet / 1048576} MB");

        foreach (var (key, name) in new[] { ("home", "pano"), ("files", "belgelerim"), ("pdf", "pdf-araclari"), ("office", "office"), ("convert", "donusturucu"), ("ocr", "ocr"), ("ai", "yapay-zeka"), ("settings", "ayarlar"), ("about", "hakkinda") })
        {
            await Check("Sayfa: " + name, async () =>
            {
                var page = window.Navigate(key);
                if (page is FilesPage f) f.Go(samples);
                await Idle(500);
                if (page.ActualHeight < 100) throw new InvalidOperationException("sayfa çizilmedi");
            });
            await Shot(name);
        }
        await Check("Sayfa gezintisi bildirim çıkarmaz", () => window.ToastCount == 0 ? Task.CompletedTask : throw new InvalidOperationException($"{window.ToastCount} beklenmeyen bildirim"));
        foreach (var tool in new[] { "merge", "split", "pages", "compress", "watermark", "protect", "unlock" })
            await Check("PDF aracı: " + tool, async () => { window.Navigate<PdfToolsPage>("pdf").Open(tool, tool == "unlock" ? null : [Path.Combine(samples, "rapor.pdf")]); await Idle(150); });
        await Shot("pdf-araci");

        await Check("PDF: aç, gez, ara, seç, vurgula, not, geri al, kaydet", async () =>
        {
            var v = await Open<PdfView>("rapor.pdf");
            v.Canvas.GoToPage(1);
            await Idle(300);
            if (v.Canvas.CurrentPage != 1) throw new InvalidOperationException("sayfa değişmedi");
            v.Canvas.GoToPage(0);
            await v.Find("rapor");
            await Idle(900);
            v.Canvas.SelectRange(0, 0, 14);
            if (v.Canvas.SelectedText.Length == 0) throw new InvalidOperationException("metin seçilemedi");
            await v.Highlight("Başlığı kontrol et");
            await v.Apply("not", (s, d) => PdfTools.AddNote(s, 0, 430, 70, "İkinci bölüm güncellenecek", "Test", d));
            await Idle(900);
            if (!v.IsModified) throw new InvalidOperationException("değişiklik işaretlenmedi");
            await Shot("pdf-goruntuleyici");
            await Save(v, "rapor-notlu.pdf");
            using var check = PdfFile.Open(Path.Combine(Hub.Store.OutputFolder, "rapor-notlu.pdf"));
            if (check.GetAnnotations().Count != 2) throw new InvalidOperationException("açıklamalar kaydedilmedi");
        });
        await Check("Word: aç, düzenle, kaydet, yeniden aç", async () =>
        {
            var v = await Open<WordView>("rapor.docx");
            await Idle(500);
            window.ClearToasts(); await Shot("word");
            var first = v.Editor.Document.Blocks.OfType<Paragraph>().First();
            new TextRange(first.ContentStart, first.ContentEnd).Text = "Değiştirilen Başlık";
            await Save(v, "rapor-duzenlendi.docx");
            v.Editor.Document.Blocks.OfType<Paragraph>().ElementAt(2).Inlines.Add(new Run(" İkinci düzenleme."));
            await Save(v, "rapor-duzenlendi.docx"); // a second save continues from the first
            var text = Core.Documents.DocxReader.Read(Path.Combine(Hub.Store.OutputFolder, "rapor-duzenlendi.docx")).ToPlainText();
            foreach (var expected in new[] { "Değiştirilen Başlık", "İkinci düzenleme.", "145.250", "Eğitim programı" })
                if (!text.Contains(expected)) throw new InvalidOperationException("eksik: " + expected);
        });
        await Check("Word: değişmeyen belge aynı kalır", async () =>
        {
            var v = await Open<WordView>("rapor.docx");
            await v.WriteTo(Path.Combine(Hub.Store.OutputFolder, "ayni.docx"));
            static string Body(string p) { using var w = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(p, false); return w.MainDocumentPart!.Document!.Body!.OuterXml; }
            if (Body(Path.Combine(samples, "rapor.docx")) != Body(Path.Combine(Hub.Store.OutputFolder, "ayni.docx"))) throw new InvalidOperationException("dokunulmayan paragraflar yeniden yazıldı");
        });
        await Check("Excel: aç, hücre değiştir, formül, kaydet", async () =>
        {
            var v = await Open<SheetView>("satis.xlsx");
            await Idle(500);
            window.ClearToasts(); await Shot("excel");
            v.Set(1, 1, "100");
            if (v.Book.Display(0, 1, 3) != "4.550,00") throw new InvalidOperationException("formül güncellenmedi: " + v.Book.Display(0, 1, 3));
            await Save(v, "satis-duzenlendi.xlsx");
        });
        await Check("PowerPoint: aç, metin değiştir, kaydet", async () =>
        {
            var v = await Open<SlidesView>("sunu.pptx");
            await Idle(900);
            v.Deck.SetText(0, v.Deck.GetTexts(0)[0].ShapeId, "Güncel Lansman");
            await Idle(300);
            window.ClearToasts(); await Shot("powerpoint");
            await Save(v, "sunu-duzenlendi.pptx");
        });
        foreach (var file in new[] { "rapor.doc", "satis.xls", "sunu.ppt", "liste.csv", "notlar.md", "sayfa.html", "ocr-tr.png", "ocr-tr.webp", "arsiv.zip", "arsiv.rar" })
            await Check("Aç: " + file, async () =>
            {
                var v = await Open<DocumentView>(file);
                await Idle(350);
                if (v.ActualHeight < 100) throw new InvalidOperationException("görüntülenmedi");
                if (file == "notlar.md") { window.ClearToasts(); await Shot("markdown"); }
            });
        await Check("Yeni belgeler", async () => { window.AddTab(WordView.CreateNew()); window.AddTab(SheetView.CreateNew()); window.AddTab(TextView.CreateNew()); await Idle(300); });

        await Check("Yazdırma ve dışa aktarma için PDF", async () =>
        {
            foreach (var v in window.OpenDocuments.Where(d => d is WordView or SheetView or SlidesView && d.FilePath is not null).ToList())
            {
                var pdf = await v.ToPdfAsync(default);
                using var f = PdfFile.Open(pdf.Path);
            }
        });
        await Check("OCR: Türkçe görsel", async () =>
        {
            var p = window.Navigate<OcrPage>("ocr");
            p.Use(Path.Combine(samples, "ocr-tr.png"));
            await Idle(700);
            await p.RunAsync();
            if (!p.Result.Contains("Toplantı Tutanağı")) throw new InvalidOperationException("beklenen metin yok: " + p.Result);
            window.ClearToasts();
            await Idle(300);
            await Shot("ocr-sonuc");
        });
        await Check("Çevrimdışı özet", async () =>
        {
            var p = window.Navigate<AiPage>("ai");
            p.AcceptFiles([Path.Combine(samples, "rapor.docx")]);
            await p.OfflineAsync();
            if (!p.Result.Contains("31.12.2026")) throw new InvalidOperationException("özet eksik");
            await Idle(400);
            await Shot("cevrimdisi-ozet");
        });
        await Check("Pencereler (iletişim kutuları)", async () =>
        {
            using var pdf = PdfFile.Open(Path.Combine(samples, "rapor.pdf"));
            await Dialog("sayfa-duzenleyici", () => PageOrganizer.Show(pdf), 900);
            await Dialog("imza", () => Controls.Ask.Signature());
            await Dialog("filigran", () => PdfForms.AskWatermark());
            await Dialog("parola", () => Controls.Ask.Password("gizli.pdf", false));
            await Dialog("ai-onay", () => Controls.Ask.SendToAi("Google Gemini", Hub.AiProvidersList[0].Info.Terms, 18240));
            await Dialog("kaydet-sorusu", () => Controls.Ask.SaveChanges("rapor.docx"));
        });
        await Check("Bozuk dosyalar uygulamayı kapatmaz", async () =>
        {
            var folder = Path.Combine(output, "bozuk");
            Directory.CreateDirectory(folder);
            foreach (var ext in new[] { "pdf", "docx", "doc", "xlsx", "xls", "pptx", "ppt", "png", "zip", "rar" })
            {
                var path = Path.Combine(folder, "bozuk." + ext);
                File.WriteAllText(path, "bu dosya bozuk içerik taşır");
                if (await window.OpenFile(path) is not null) throw new InvalidOperationException(ext + " açılmış göründü");
            }
            await window.OpenFile(Path.Combine(folder, "yok.pdf"));
        });
        await Check("Sekmeleri kapat ve belleği bırak", async () =>
        {
            foreach (var v in window.OpenDocuments.ToList()) await window.CloseDocument(v, ask: false);
            window.ClearToasts();
            window.Navigate("home");
            await Idle(300);
            await Shot("pano-son");
        });
        await Check("Aç-kapat döngüsü bellek sızdırmaz", async () =>
        {
            async Task<long> Cycle(int n)
            {
                for (var i = 0; i < n; i++)
                    foreach (var f in new[] { "rapor.pdf", "rapor.docx", "satis.xlsx", "sunu.pptx" })
                    {
                        var v = await Open<DocumentView>(f);
                        await Idle(60);
                        await window.CloseDocument(v, ask: false);
                    }
                await Idle(300);
                for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
                return GC.GetTotalMemory(true);
            }
            var before = await Cycle(3);
            var after = await Cycle(8);
            Step("Yönetilen bellek (3. ve 11. tur)", () => $"{before / 1048576.0:0.0} MB → {after / 1048576.0:0.0} MB");
            if (after > before * 1.25 + 4_000_000) throw new InvalidOperationException("bellek büyüyor");
        });
        await Check("Özgün dosyalar hiç değişmedi", () =>
        {
            var now = Fingerprints();
            var changed = originals.Where(o => !now.TryGetValue(o.Key, out var h) || h != o.Value).Select(o => o.Key).ToList();
            return changed.Count == 0 ? Task.CompletedTask : throw new InvalidOperationException(string.Join(", ", changed));
        });
        Step("Son bellek", () => $"{Environment.WorkingSet / 1048576} MB");

        var logs = Directory.GetFiles(AppPaths.Logs).Select(File.ReadAllText).Sum(t => t.Split('\n').Count(l => l.Contains(" HATA  Arayüz hatası")));
        if (logs > 0) { _failed++; _report.AppendLine($"HATA  Yakalanmamış arayüz hatası: {logs}"); }
        _report.Insert(0, $"DocuMind {typeof(SelfTest).Assembly.GetName().Version} öz test – {(_failed == 0 ? "BAŞARILI" : _failed + " HATA")}\n{Environment.OSVersion} · .NET {Environment.Version}\n\n");
        File.WriteAllText(Path.Combine(output, "rapor.txt"), _report.ToString());
        foreach (var v in window.OpenDocuments.ToList()) await window.CloseDocument(v, ask: false);
        Application.Current.Shutdown(_failed == 0 ? 0 : 1);
    }

    private Dictionary<string, string> Fingerprints() => Directory.GetFiles(samples).ToDictionary(f => Path.GetFileName(f)!, f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));

    private async Task<T> Open<T>(string file) where T : DocumentView
    {
        if (window.OpenDocuments.FirstOrDefault(d => d.Title == file) is { } old) await window.CloseDocument(old, ask: false);
        return await window.OpenFile(Path.Combine(samples, file)) as T ?? throw new InvalidOperationException("açılamadı: " + file);
    }

    private static async Task Save(DocumentView v, string name)
    {
        if (!await v.WriteTo(Path.Combine(Hub.Store.OutputFolder, name))) throw new InvalidOperationException("kaydedilemedi: " + name);
        if (v.IsModified) throw new InvalidOperationException("kayıttan sonra değişmiş görünüyor");
    }

    private void Step(string name, Func<string> value) => _report.AppendLine($"BİLGİ {name}: {value()}");

    private async Task Check(string name, Func<Task> test)
    {
        var t = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await test();
            _report.AppendLine($"TAMAM {name} ({t.ElapsedMilliseconds} ms)");
        }
        catch (Exception e)
        {
            _failed++;
            _report.AppendLine($"HATA  {name}: {e.Message}");
            Log.Error("Öz test: " + name, e);
        }
        File.WriteAllText(Path.Combine(output, "rapor.txt"), _report.ToString());
    }

    private async Task Idle(int ms)
    {
        await Task.Delay(ms);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Opens a modal dialog, takes its picture and cancels it.</summary>
    private async Task Dialog(string name, Action open, int wait = 350)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(wait) };
        Exception? error = null;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var d = Application.Current.Windows.OfType<Controls.DialogShell>().LastOrDefault();
            if (d is null) { error = new InvalidOperationException(name + " açılmadı"); return; }
            Picture((FrameworkElement)d.Content, name, null);
            d.DialogResult = false;
        };
        timer.Start();
        open();
        await Idle(50);
        if (error is not null) throw error;
    }

    private async Task Shot(string name)
    {
        await Idle(250);
        Picture((FrameworkElement)window.Content, name, window.Background);
    }

    private void Picture(FrameworkElement root, string name, Brush? background)
    {
        var dpi = VisualTreeHelper.GetDpi(root);
        var bmp = new RenderTargetBitmap((int)((root.ActualWidth + root.Margin.Left * 2) * dpi.DpiScaleX), (int)((root.ActualHeight + root.Margin.Top * 2) * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        if (background is not null)
        {
            var back = new DrawingVisual();
            using (var dc = back.RenderOpen()) dc.DrawRectangle(background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            bmp.Render(back);
        }
        bmp.Render(root);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
        using var s = File.Create(Path.Combine(output, $"{++_shot:00}-{name}.png"));
        png.Save(s);
    }
}

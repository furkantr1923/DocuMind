using System.IO;
using System.Windows;
using System.Windows.Controls;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.Core.Ai;
using DocuMind.Core.Common;
using DocuMind.Core.Data;
using DocuMind.Core.Ocr;

namespace DocuMind.App.Pages;

/// <summary>Every change is stored immediately; there is no separate save step.</summary>
public sealed class SettingsPage : PageBase
{
    private Border? _aiCard;

    public override void Entered()
    {
        var s = Hub.Store;
        var folder = new TextBox { Text = s.OutputFolder };

        var general = Card(Stack(H2("Genel"),
            Field("Açılışta göster", Combo([(StartPage.Dashboard, "Gösterge paneli"), (StartPage.MyDocuments, "Belgelerim"), (StartPage.LastDocuments, "Son çalıştığım belgeler")], s.StartPage, v => s.StartPage = v)),
            Switch("Pencereyi ekranı kaplamış olarak başlat", s.StartMaximized, v => s.StartMaximized = v), Switch("Küçük animasyonları göster", s.Animations, v => s.Animations = v)));
        var documents = Card(Stack(H2("Belgeler"), Field("Varsayılan çıktı klasörü", FolderBox(folder, v => s.OutputFolder = v), "Kaydetme pencereleri ve dönüştürücü bu klasörle başlar."),
            Switch("Desteklenen dosyaları DocuMind sekmesinde aç", s.OpenInTab, v => s.OpenInTab = v), Small("Kapalıysa dosyalar Windows'taki varsayılan programla açılır.", -8),
            Gap(Switch("Desteklenmeyen türler için başka program öner", s.OpenUnsupportedExternally, v => s.OpenUnsupportedExternally = v), top: 14, bottom: 14),
            Switch("Son açılan belgeleri hatırla", s.KeepRecents, v => { s.KeepRecents = v; if (!v) s.ClearRecents(); }), Btn("Geçmişi temizle", () => { s.ClearRecents(); Ui.Success("Son açılanlar temizlendi."); })));

        var temp = Body("Hesaplanıyor…", 12);
        void Measure() => _ = Task.Run(TempFiles.LeftoverBytes).ContinueWith(t => temp.Text = t.IsCompletedSuccessfully ? $"Eski oturumlardan kalan geçici dosya: {FileFormats.SizeText(t.Result)}" : "", TaskScheduler.FromCurrentSynchronizationContext());
        Measure();
        var tempCard = Card(Stack(H2("Geçici dosyalar"), Body("Belgelerin çalışma kopyaları yalnızca kullanıcı klasörünüzde tutulur ve DocuMind kapanınca silinir.", 10), temp,
            Switch("Açılışta kalan geçici dosyaları temizle", s.CleanTempOnStart, v => s.CleanTempOnStart = v), Btn("Şimdi temizle", () => { TempFiles.CleanLeftovers(); Measure(); Ui.Success("Geçici dosyalar temizlendi."); })));

        var engines = Card(Stack(H2("Dönüştürme motoru"), Field("Office belgelerini PDF'e dönüştürürken", Combo([(EngineChoice.Automatic, "Kuruluysa Microsoft Office ya da LibreOffice kullan"), (EngineChoice.BuiltInOnly, "Her zaman yerleşik motoru kullan")], s.Engine, v => { s.Engine = v; Hub.Engines.Enabled = v == EngineChoice.Automatic; }),
            "Bulunan yardımcı programlar: " + Hub.Engines.Describe(), 0)));

        var ocr = Card(Stack(H2("OCR dilleri"), Body("Kurulu diller: " + string.Join(", ", OcrEngine.Languages().Select(l => l.Name)), 8),
            Small("Başka bir dil eklemek için ilgili .traineddata dosyasını indirip aşağıdaki klasöre kopyalayın (Tesseract “tessdata_fast” projesi, ücretsiz). Örnek: Almanca için deu.traineddata.", 0),
            Gap(Row(Btn("Dil klasörünü aç", () => Ui.ShowInFolder(AppPaths.UserTessdata), icon: "FolderOpen"), Gap(Btn("Dil dosyaları sayfası", () => Ui.OpenLink("https://github.com/tesseract-ocr/tessdata_fast"), "Ghost", "External"), 8)), top: 12)));

        _aiCard = Card(AiSection());
        var privacy = Card(Stack(H2("Gizlilik"), Body("DocuMind kullanım verisi toplamaz ve arka planda internete bağlanmaz. İnternete yalnızca siz “Yapay zekâ ile özetle” ya da “Modelleri getir” dediğinizde bağlanır.", 12),
            Row(Btn("Günlük klasörünü aç", () => Ui.ShowInFolder(AppPaths.Logs), icon: "FolderOpen"), Gap(Btn("DocuMind hakkında", () => Ui.Main.Navigate("about"), "Ghost", "Info"), 8))));

        Content = Scroll(Stack(Header("Ayarlar", "Değişiklikler hemen kaydedilir ve yeniden başlatınca korunur."), Columns(16, (Stack(_aiCard, engines, ocr), Star(1.15)), (Stack(general, documents, tempCard, privacy), Star()))));
    }

    public void ShowAi() => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => _aiCard?.BringIntoView());

    private static StackPanel AiSection()
    {
        var s = Hub.Store;
        var body = new StackPanel();
        var provider = Combo(Hub.AiProvidersList.Select(p => (p.Info.Id, p.Info.Name)), s.AiProvider, id => { s.AiProvider = id; Show(); });
        void Show()
        {
            body.Children.Clear();
            var p = Hub.CurrentProvider;
            var id = p.Info.Id;
            var now = Hub.SettingsFor(p);
            body.Children.Add(new Border { Background = Ui.Brush("Raised"), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 16), Child = Body(p.Info.Terms) });

            if (p.Info.EndpointEditable)
            {
                var url = new TextBox { Text = now.Endpoint };
                url.LostFocus += (_, _) => s.SetAiEndpoint(id, url.Text);
                body.Children.Add(Field("Sunucu adresi", url, "Ollama için: http://localhost:11434/v1 — LM Studio için: http://localhost:1234/v1"));
            }

            var key = new PasswordBox();
            var saved = !string.IsNullOrEmpty(now.ApiKey);
            var state = Small(saved ? "Anahtar kayıtlı. Windows hesabınıza bağlı olarak şifrelenmiş saklanır." : p.Info.NeedsKey ? "Anahtar yalnızca bu bilgisayarda, Windows hesabınıza bağlı şifreyle saklanır." : "Yerel sunucularda genellikle gerekmez.");
            var store = Btn("Kaydet", () =>
            {
                if (key.Password.Trim().Length == 0) { Ui.Info("Önce anahtarı yapıştırın."); return; }
                s.SetAiKey(id, key.Password);
                key.Clear();
                Ui.Success("API anahtarı kaydedildi.");
                Show();
            });
            DockPanel.SetDock(store, Dock.Right);
            body.Children.Add(Field("API anahtarı", new DockPanel { Children = { Gap(store, 8), key } }, bottom: 0));
            body.Children.Add(state);
            var links = Row(Btn(p.Info.NeedsKey ? "Ücretsiz anahtar al" : "Ollama hakkında", () => Ui.OpenLink(p.Info.KeyPage), "Ghost", "External"));
            links.Margin = new Thickness(-10, 4, 0, 14);
            if (saved) links.Children.Add(Btn("Anahtarı sil", () => { if (Ask.Confirm("Anahtar silinsin mi?", $"Kayıtlı {p.Info.Name} anahtarı bu bilgisayardan silinecek.", "Sil", true)) { s.SetAiKey(id, null); Show(); } }, "Ghost", "Trash"));
            body.Children.Add(links);

            var model = new ComboBox { IsEditable = true, Text = now.Model, ItemsSource = new[] { now.Model }.Where(m => m.Length > 0).ToList() };
            model.LostFocus += (_, _) => s.SetAiModel(id, model.Text);
            model.SelectionChanged += (_, _) => { if (model.SelectedItem is string m) s.SetAiModel(id, m); };
            var fetch = Btn("Modelleri getir", async () =>
            {
                IReadOnlyList<string> list = [];
                if (!await Ui.Run("Model listesi alınıyor", async (_, ct) => list = await p.ListModelsAsync(Hub.SettingsFor(p), ct))) return;
                var current = model.Text;
                model.ItemsSource = list;
                model.Text = current;
                model.IsDropDownOpen = list.Count > 0;
                Ui.Success($"{list.Count} model bulundu.");
            });
            DockPanel.SetDock(fetch, Dock.Right);
            body.Children.Add(Field("Model", new DockPanel { Children = { Gap(fetch, 8), model } }, "Servisler modelleri zamanla değiştirir. Hata alırsanız güncel listeyi getirip başka bir model seçin."));

            if (s.AiConsent(id)) body.Children.Add(Switch("Belge göndermeden önce sorma", true, v => { s.SetAiConsent(id, v); }));
            var test = Btn("Bağlantıyı dene", async () =>
            {
                s.SetAiModel(id, model.Text);
                var answer = "";
                if (await Ui.Run("Bağlantı deneniyor", async (_, ct) => answer = await p.CompleteAsync("Kısa yanıt ver.", "Yalnızca \"hazır\" yaz.", Hub.SettingsFor(p), ct))) Ui.Success($"{p.Info.Name} yanıt verdi: {(answer.Length > 60 ? answer[..60] + "…" : answer)}");
            }, icon: "Check");
            body.Children.Add(test);
        }
        Show();
        return Stack(H2("Yapay zekâ sağlayıcısı"), Field("Sağlayıcı", provider), body);
    }
}

public sealed class AboutPage : PageBase
{
    public AboutPage()
    {
        var version = typeof(AboutPage).Assembly.GetName().Version!.ToString(3);
        var logo = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/logo.png")), Width = 84, Height = 84, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(logo, System.Windows.Media.BitmapScalingMode.HighQuality);
        static UIElement Line(string label, string value) => Gap(Columns(12, (new TextBlock { Text = label, Foreground = Ui.Brush("Muted") }, new GridLength(120)), (new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap }, Star())), bottom: 8);
        var formats = FileFormats.All.GroupBy(f => f.Category).Select(g => Line(FileFormats.CategoryName(g.Key), string.Join(", ", g.Select(f => f.Extension.TrimStart('.').ToUpperInvariant()))
            + (g.All(f => f.Abilities.HasFlag(FormatAbility.Edit)) ? " · görüntüleme ve düzenleme" : " · yalnızca görüntüleme"))).ToArray();
        static UIElement Help(string q, string a) => Gap(Stack(new TextBlock { Text = q, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 3) }, Body(a)), bottom: 14);

        Content = Scroll(Stack(
            Card(Columns(22, (logo, GridLength.Auto), (Stack(new TextBlock { Text = "DocuMind", Style = Ui.Style("H1") }, Gap(Body("Belge yönetimi, PDF araçları, Office çalışma alanı ve yapay zekâ destekli özetleme."), top: 4, bottom: 14),
                Line("Sürüm", version), Line("Geliştirici", "Furkan Baykal"), Line("Telif hakkı", "© 2026 Furkan Baykal. Tüm hakları saklıdır."), Line("Çalışma ortamı", $".NET {Environment.Version} · Windows 64 bit"),
                Gap(Row(Btn("Üçüncü taraf lisansları", ShowLicenses, icon: "File"), Gap(Btn("Günlük klasörü", () => Ui.ShowInFolder(AppPaths.Logs), "Ghost", "FolderOpen"), 8)), top: 8)), Star()))),
            Columns(16, (Card(Stack([H2("Desteklenen biçimler"), .. formats])), Star()),
                (Card(Stack(H2("Kısa yardım"),
                    Help("Dosyaları nasıl açarım?", "“Dosya aç” düğmesini kullanın ya da dosyaları pencereye sürükleyin. Araç sayfalarında sürüklenen dosyalar o araca eklenir."),
                    Help("Özgün dosyam değişir mi?", "Hayır. Üzerine yazmadan önce her zaman onay istenir. PDF işlemleri çalışma kopyasında yapılır ve Ctrl+Z ile geri alınır."),
                    Help("PDF içindeki metni değiştirebilir miyim?", "PDF'in mevcut metni düzenlenemez. Üzerine metin, not, imza ve filigran ekleyebilir; sayfaları düzenleyebilirsiniz."),
                    Help("Belgelerim internete gider mi?", "Yalnızca siz yapay zekâ özetini başlatırsanız, onayınızdan sonra belgenin metni seçtiğiniz servise gönderilir."),
                    Help("Kısayollar", "Ctrl+O aç · Ctrl+S kaydet · Ctrl+P yazdır · Ctrl+F belgede ara · Ctrl+E dosya ara · Ctrl+W sekmeyi kapat · Ctrl+Tab sonraki sekme"))), Star()))));
    }

    private static void ShowLicenses()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        if (!File.Exists(path)) { Ui.Error("Lisans dosyası bulunamadı."); return; }
        _ = Ui.Main.OpenFile(path);
    }
}

using System.IO;
using System.Windows;
using System.Windows.Controls;
using DocuMind.App.Services;
using DocuMind.App.Viewers;
using DocuMind.Core.Common;

namespace DocuMind.App.Pages;

public sealed class HomePage : PageBase
{
    private readonly StackPanel _recent = new(), _favorites = new();

    public HomePage()
    {
        var actions = Tiles(210,
            Tile("FolderOpen", "Dosya aç", "PDF, Word, Excel, PowerPoint, metin, görsel ya da arşiv", () => _ = Ui.Main.OpenFiles(Ui.PickFiles("Dosya aç", Ui.AllFilter))),
            Tile("Merge", "PDF birleştir", "Birden çok PDF'i istediğiniz sırayla tek dosya yapın", () => Ui.Main.Navigate<PdfToolsPage>("pdf").Open("merge"), "KindPdf"),
            Tile("Convert", "Dönüştür", "Belgeleri PDF'e, PDF'i görsel ya da metne çevirin", () => Ui.Main.Navigate("convert"), "KindWord"),
            Tile("Ocr", "Metin tanı", "Tarama ve görsellerdeki yazıyı metne dönüştürün", () => Ui.Main.Navigate("ocr"), "KindImage"),
            Tile("Ai", "Belgeyi özetle", "Kısa, ayrıntılı ya da yapılandırılmış özet alın", () => Ui.Main.Navigate("ai")));

        var recentHead = new DockPanel { LastChildFill = false };
        recentHead.Children.Add(H2("Son açılanlar"));
        var clear = Btn("Geçmişi temizle", () => { Hub.Store.ClearRecents(); Entered(); }, "Ghost");
        clear.Height = 28;
        clear.VerticalAlignment = VerticalAlignment.Top;
        clear.Margin = new Thickness(0, -4, -6, 0);
        clear.Foreground = Ui.Brush("Muted");
        DockPanel.SetDock(clear, Dock.Right);
        recentHead.Children.Add(clear);

        Content = Scroll(Stack(Header("Hoş geldiniz", "Belgelerinizi açın, düzenleyin, dönüştürün ve özetleyin. Özetleme dışında her şey bu bilgisayarda, internetsiz çalışır."), actions,
            Gap(Columns(16, (Card(Stack(recentHead, _recent), 0), Star(1.7)), (Card(Stack(H2("Sık kullanılanlar"), _favorites), 0), Star())), top: 14)));
    }

    public override void Entered()
    {
        _recent.Children.Clear();
        var recents = Hub.Store.Recents(8);
        if (!Hub.Store.KeepRecents) _recent.Children.Add(Body("Son açılanlar geçmişi Ayarlar'dan kapatılmış."));
        else if (recents.Count == 0) _recent.Children.Add(Empty("Clock", "Henüz belge açmadınız", "Açtığınız belgeler burada listelenir. Dosyaları pencereye sürükleyip bırakabilirsiniz."));
        foreach (var r in recents)
        {
            var menu = new ContextMenu();
            var p = r.Path;
            menu.Items.Add(Ui.Item("FolderOpen", "Klasörde göster", () => Ui.ShowInFolder(p)));
            menu.Items.Add(Ui.Item("Star", Hub.Store.IsFavorite(p) ? "Sık kullanılanlardan çıkar" : "Sık kullanılanlara ekle", () => { Hub.Store.ToggleFavorite(p); Entered(); }));
            menu.Items.Add(Ui.Item("Close", "Listeden kaldır", () => { Hub.Store.RemoveRecent(p); Entered(); }));
            var exists = File.Exists(p);
            var line = FileLine(p, exists ? Ago(r.OpenedAt) : "bulunamadı", () => _ = Ui.Main.OpenFile(p), menu);
            if (!exists) line.Opacity = 0.55;
            _recent.Children.Add(line);
        }

        _favorites.Children.Clear();
        var favorites = Hub.Store.Favorites();
        if (favorites.Count == 0) _favorites.Children.Add(Empty("Star", "Sık kullanılan yok", "Bir dosyaya ya da klasöre sağ tıklayıp “Sık kullanılanlara ekle”yi seçin."));
        foreach (var f in favorites)
        {
            var menu = new ContextMenu();
            menu.Items.Add(Ui.Item("Star", "Sık kullanılanlardan çıkar", () => { Hub.Store.ToggleFavorite(f.Path); Entered(); }));
            menu.Items.Add(Ui.Item("FolderOpen", "Klasörde göster", () => Ui.ShowInFolder(f.Path)));
            _favorites.Children.Add(FileLine(f.Path, "", () => _ = Ui.Main.OpenFile(f.Path), menu));
        }
    }

    internal static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "az önce";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} dk önce";
        if (t.Date == DateTime.Today) return $"bugün {t:HH:mm}";
        if (t.Date == DateTime.Today.AddDays(-1)) return $"dün {t:HH:mm}";
        return t.ToString("d MMM yyyy", TurkishText.Culture);
    }
}

public sealed class OfficePage : PageBase
{
    private readonly StackPanel _recent = new();

    public OfficePage()
    {
        var open = Tiles(230,
            Tile("Word", "Word belgesi aç", "DOCX ve DOC: metin, biçim, liste, tablo ve görseller", () => Pick("Word|*.docx;*.doc"), "KindWord"),
            Tile("Excel", "Excel dosyası aç", "XLSX, XLS ve CSV: değer, formül ve temel biçim", () => Pick("Excel ve CSV|*.xlsx;*.xls;*.csv"), "KindExcel"),
            Tile("Slides", "PowerPoint sunusu aç", "PPTX ve PPT: görüntüleme, metin düzenleme, sıralama", () => Pick("PowerPoint|*.pptx;*.ppt"), "KindPowerPoint"));
        var create = Row(Btn("Yeni Word belgesi", () => Ui.Main.AddTab(WordView.CreateNew()), icon: "Plus"), Gap(Btn("Yeni Excel çalışma kitabı", () => Ui.Main.AddTab(SheetView.CreateNew()), icon: "Plus"), 10), Gap(Btn("Yeni metin dosyası", () => Ui.Main.AddTab(TextView.CreateNew()), icon: "Plus"), 10));

        static Border Info(string icon, string title, string text) => Card(Columns(14, (new Controls.Icon { Kind = icon, Size = 20, Foreground = Ui.Brush("Accent"), VerticalAlignment = VerticalAlignment.Top }, GridLength.Auto), (Stack(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) }, Body(text)), Star())), 12);
        Content = Scroll(Stack(Header("Office çalışma alanı", "Office belgelerini Microsoft Office kurulu olmadan açın ve temel düzenlemeleri yapın."), open, Gap(create, top: 6, bottom: 24),
            Columns(16, (Card(Stack(H2("Son Office belgeleri"), _recent), 0), Star(1.3)), (Stack(
                Info("Shield", "Özgün biçim korunur", "Word'de yalnızca değişen paragraflar yeniden yazılır. Dokunmadığınız grafik, üst bilgi ve stiller olduğu gibi kalır."),
                Info("Info", "Ne düzenlenemez?", "Grafik, SmartArt, denklem, makro ve animasyonlar korunur ama burada düzenlenmez. Bunlar için Microsoft Office ya da LibreOffice kullanın."),
                Info("Convert", "Eski biçimler", "DOC ve PPT dosyaları dönüştürülerek açılır; değişiklikler DOCX ve PPTX olarak kaydedilir. XLS kendi biçiminde kaydedilir.")), Star()))));
    }

    private static void Pick(string filter) => _ = Ui.Main.OpenFiles(Ui.PickFiles("Belge aç", filter));

    public override void Entered()
    {
        _recent.Children.Clear();
        var list = Hub.Store.Recents().Where(r => (FileFormats.CategoryOf(r.Path) is FileCategory.Word or FileCategory.Excel or FileCategory.PowerPoint || r.Path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) && File.Exists(r.Path)).Take(7).ToList();
        if (list.Count == 0) _recent.Children.Add(Empty("Office", "Henüz Office belgesi yok", "Yukarıdan bir dosya açın ya da yeni bir belge oluşturun."));
        foreach (var r in list) _recent.Children.Add(FileLine(r.Path, HomePage.Ago(r.OpenedAt), () => _ = Ui.Main.OpenFile(r.Path)));
    }
}

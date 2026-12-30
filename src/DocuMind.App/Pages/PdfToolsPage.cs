using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.App.Viewers;
using DocuMind.Core.Common;
using DocuMind.Core.Pdf;

namespace DocuMind.App.Pages;

/// <summary>Tool catalogue; each tool opens a small form on the same page.</summary>
public sealed class PdfToolsPage : PageBase
{
    private readonly ContentControl _host = new() { Focusable = false };
    private readonly ScrollViewer _catalogue;
    private ToolForm? _form;

    public PdfToolsPage()
    {
        _catalogue = Scroll(Stack(Header("PDF araçları", "Bir işlem seçin. Sonuç her zaman yeni bir dosyaya yazılır; özgün PDF değişmez."),
            H2("Sayfalar"), Tiles(240,
                Tile("Merge", "Birleştir", "Birden çok PDF'i sıralayıp tek dosya yapın", () => Open("merge"), "KindPdf"),
                Tile("Split", "Böl", "Sayfa aralıklarına ya da eşit parçalara ayırın", () => Open("split"), "KindPdf"),
                Tile("Pages", "Sayfaları düzenle", "Sayfaları silin, döndürün ve yeniden sıralayın", () => Open("pages"), "KindPdf"),
                Tile("Compress", "Sıkıştır", "Büyük görselleri küçülterek dosya boyutunu azaltın", () => Open("compress"), "KindPdf")),
            H2("İçerik", 12), Tiles(240,
                Tile("Highlight", "Oku, vurgula, yorumla", "Belgeyi açıp vurgu, yorum ve not ekleyin", OpenViewer),
                Tile("Pen", "İmza ekle", "İmzanızı çizin ve sayfaya yerleştirin", OpenViewer),
                Tile("Watermark", "Filigran ekle", "Tüm sayfalara “TASLAK” gibi bir metin basın", () => Open("watermark"))),
            H2("Güvenlik ve dönüştürme", 12), Tiles(240,
                Tile("Lock", "Parola koy", "PDF'i AES-256 ile şifreleyin", () => Open("protect"), "KindExcel"),
                Tile("Unlock", "Parolayı kaldır", "Parolasını bildiğiniz PDF'in korumasını kaldırın", () => Open("unlock"), "KindExcel"),
                Tile("Convert", "Belgeyi PDF yap", "Word, Excel, PowerPoint, metin, HTML ve görseller", () => Ui.Main.Navigate("convert"), "KindWord"),
                Tile("Image", "PDF'i dışa aktar", "PNG, JPEG, TXT ya da DOCX (yalnızca metin)", () => Ui.Main.Navigate("convert"), "KindWord"))));
        _host.Content = _catalogue;
        Content = _host;
    }

    private static void OpenViewer() => _ = Ui.Main.OpenFiles(Ui.PickFiles("PDF açın", Ui.PdfFilter, false));

    public void Open(string tool, IReadOnlyList<string>? files = null)
    {
        _form = tool switch
        {
            "merge" => new MergeForm(), "split" => new SplitForm(), "pages" => new PagesForm(), "compress" => new CompressForm(),
            "watermark" => new WatermarkForm(), "protect" => new ProtectForm(), _ => new UnlockForm()
        };
        _form.Back += () => { _host.Content = _catalogue; _form = null; };
        _host.Content = _form;
        if (files is not null) _form.Add(files);
    }

    public override bool AcceptFiles(IReadOnlyList<string> files)
    {
        var pdfs = files.Where(f => FileFormats.CategoryOf(f) == FileCategory.Pdf).ToList();
        if (_form is null || pdfs.Count == 0) return false;
        _form.Add(pdfs);
        return true;
    }

    // ---- forms ----------------------------------------------------------------------------------------------------

    internal abstract class ToolForm : PageBase
    {
        private readonly StackPanel _list = new();
        private readonly TextBlock _hint;
        protected List<PdfSource> Files { get; } = [];
        private readonly Dictionary<string, int> _pageCounts = [];
        protected virtual bool Many => false;
        public event Action? Back;

        protected ToolForm(string title, string text, string action, Func<StackPanel> options)
        {
            var back = Btn("PDF araçları", () => Back?.Invoke(), "Ghost", "ArrowLeft");
            back.Margin = new Thickness(-10, -8, 0, 8);
            back.Foreground = Ui.Brush("Muted");
            _hint = Body(Many ? "PDF dosyalarını seçin ya da buraya sürükleyin." : "Bir PDF seçin ya da buraya sürükleyin.");
            var pick = Btn(Many ? "PDF ekle" : "PDF seç", () => Add(Ui.PickFiles("PDF seçin", Ui.PdfFilter, Many)), icon: "Plus");
            var form = options();
            var run = Btn(action, () => { if (Validate()) _ = RunAsync(); }, "Primary");
            run.Margin = new Thickness(0, 6, 0, 0);
            form.Children.Add(run);
            Content = Scroll(Stack(back, Header(title, text), Columns(16, (Card(Stack(H2(Many ? "Dosyalar" : "Dosya"), _hint, _list, Gap(pick, top: 12))), Star(1.3)), (Card(form), Star()))));
        }

        public void Add(IReadOnlyList<string> files)
        {
            foreach (var f in Many ? files : files.Take(1))
            {
                if (Files.Any(x => SafePaths.Same(x.Path, f)) && !Many) return;
                if (OpenChecked(f) is not { } source) continue;
                if (!Many) Files.Clear();
                Files.Add(source);
            }
            Refresh();
        }

        /// <summary>Verifies the file right away and asks for its password when there is one.</summary>
        private PdfSource? OpenChecked(string path)
        {
            string? password = null;
            while (true)
            {
                try
                {
                    using var pdf = PdfFile.Open(path, password);
                    _pageCounts[path] = pdf.PageCount;
                    OnOpened(pdf);
                    return new PdfSource(path, password);
                }
                catch (PasswordRequiredException e)
                {
                    password = Ask.Password(Path.GetFileName(path), e.WrongPassword);
                    if (password is null) return null;
                }
                catch (Exception e) { Ui.Error(e, "PDF açılamadı"); return null; }
            }
        }

        protected virtual void OnOpened(PdfFile pdf) { }

        private void Refresh()
        {
            _list.Children.Clear();
            _hint.Visibility = Files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            for (var i = 0; i < Files.Count; i++)
            {
                var n = i;
                var f = Files[i];
                Button Small(string icon, string tip, Action run, bool on = true)
                {
                    var b = new Button { Style = Ui.Style("IconBtn"), Width = 28, Height = 28, Content = new Icon { Kind = icon, Size = 14 }, ToolTip = tip, IsEnabled = on };
                    b.Click += (_, _) => { run(); Refresh(); };
                    return b;
                }
                var tools = Row(new TextBlock { Text = $"{_pageCounts[f.Path]} sayfa", Foreground = Ui.Brush("Faint"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) });
                if (Many)
                {
                    tools.Children.Add(Small("Up", "Yukarı taşı", () => (Files[n - 1], Files[n]) = (Files[n], Files[n - 1]), n > 0));
                    tools.Children.Add(Small("Down", "Aşağı taşı", () => (Files[n + 1], Files[n]) = (Files[n], Files[n + 1]), n < Files.Count - 1));
                }
                tools.Children.Add(Small("Close", "Listeden çıkar", () => Files.RemoveAt(n)));
                DockPanel.SetDock(tools, Dock.Right);
                var icon = new Icon { Kind = "Pdf", Size = 18, Foreground = Ui.Brush("KindPdf"), Margin = new Thickness(0, 0, 10, 0) };
                DockPanel.SetDock(icon, Dock.Left);
                _list.Children.Add(new Border { Background = Ui.Brush("Raised"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 6, 6), Margin = new Thickness(0, 0, 0, 6), Child = new DockPanel { Children = { tools, icon, new TextBlock { Text = Path.GetFileName(f.Path), ToolTip = f.Path, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } } } });
            }
        }

        private bool Validate()
        {
            if (Files.Count == 0) { Ui.Info(Many ? "Önce PDF dosyalarını ekleyin." : "Önce bir PDF seçin."); return false; }
            return true;
        }

        protected int PageCount => _pageCounts[Files[0].Path];
        protected abstract Task RunAsync();

        /// <summary>Asks where to save, runs the operation and offers to open the result.</summary>
        protected async Task Produce(string busy, string suffix, Action<PdfSource, string, IProgress<double>, CancellationToken> work, Func<string>? message = null)
        {
            var source = Files[0];
            var name = $"{Path.GetFileNameWithoutExtension(source.Path)} - {suffix}.pdf";
            if (Ui.PickSave("Sonucu kaydet", Path.Combine(Ui.OutputFolder(), name), Ui.PdfFilter) is not { } target) return;
            if (await Ui.Run(busy, (p, ct) => work(source, target, p, ct)) && File.Exists(target))
                Ui.Success(message?.Invoke() ?? $"Kaydedildi: {Path.GetFileName(target)}", "Aç", () => _ = Ui.Main.OpenFile(target));
        }
    }

    private sealed class MergeForm() : ToolForm("PDF birleştir", "Dosyalar listedeki sırayla birleştirilir.", "Birleştir", () => Stack(H2("Sıralama"), Body("Dosyaları ok düğmeleriyle taşıyın. Aynı dosyayı birden çok kez ekleyebilirsiniz.", 12), Small("Yer imleri ve doldurulabilir form alanları birleştirilmiş dosyaya aktarılmaz.", 0)))
    {
        protected override bool Many => true;
        protected override async Task RunAsync()
        {
            if (Files.Count < 2) { Ui.Info("Birleştirmek için en az iki PDF ekleyin."); return; }
            var files = Files.ToList();
            await Produce("PDF'ler birleştiriliyor", "birleştirilmiş", (_, target, p, ct) => PdfTools.Merge(files, target, p, ct));
        }
    }

    private sealed class SplitForm : ToolForm
    {
        private readonly TextBox _ranges, _every;
        private readonly RadioButton _byRange;

        public SplitForm() : this(new TextBox { Tag = "Örnek: 1-3, 5, 8-" }, new TextBox { Text = "1" }, new RadioButton { Content = "Aralıklara göre", Style = Ui.Style("Segment"), IsChecked = true }) { }

        private SplitForm(TextBox ranges, TextBox every, RadioButton byRange) : base("PDF böl", "Her aralık ayrı bir PDF dosyası olur.", "Klasör seç ve böl", () =>
        {
            var byCount = new RadioButton { Content = "Eşit parçalara", Style = Ui.Style("Segment") };
            var a = Field("Sayfa aralıkları", ranges, "Virgülle ayırın. “8-” 8. sayfadan sona kadar demektir.");
            var b = Field("Her dosyadaki sayfa sayısı", every, "1 yazarsanız her sayfa ayrı dosya olur.");
            b.Visibility = Visibility.Collapsed;
            byRange.Checked += (_, _) => { a.Visibility = Visibility.Visible; b.Visibility = Visibility.Collapsed; };
            byCount.Checked += (_, _) => { a.Visibility = Visibility.Collapsed; b.Visibility = Visibility.Visible; };
            return Stack(H2("Bölme biçimi"), Gap(Row(byRange, byCount), bottom: 10), a, b);
        })
            => (_ranges, _every, _byRange) = (ranges, every, byRange);

        protected override async Task RunAsync()
        {
            List<IReadOnlyList<int>> groups = [];
            if (!Ui.Try("Bölme", () => groups = _byRange.IsChecked == true ? PdfTools.ParseRanges(_ranges.Text, PageCount)
                    : PdfTools.EveryN(PageCount, int.TryParse(_every.Text, out var n) ? n : throw new DocuMindException("Sayfa sayısını rakamla yazın.")))) return;
            if (Ui.PickFolder("Parçaların kaydedileceği klasör", Ui.OutputFolder()) is not { } folder) return;
            var source = Files[0];
            List<string> made = [];
            if (await Ui.Run("PDF bölünüyor", (p, ct) => made = PdfTools.Split(source, groups, folder, p, ct))) Ui.Saved($"{made.Count:N0} dosya oluşturuldu.", made.Count == 1 ? made[0] : folder);
        }
    }

    private sealed class PagesForm() : ToolForm("Sayfaları düzenle", "Sayfaları önizleyerek silin, döndürün ve sıralayın.", "Sayfaları göster", () => Stack(H2("Nasıl çalışır?"), Body("PDF'i seçin, ardından açılan pencerede sayfaları düzenleyin. Kaydetmeden önce sonucu görürsünüz.", 12)))
    {
        protected override async Task RunAsync()
        {
            IReadOnlyList<PagePlan>? plan = null;
            var source = Files[0];
            Ui.Try("Sayfalar gösterilemedi", () => { using var pdf = PdfFile.Open(source.Path, source.Password); plan = PageOrganizer.Show(pdf); });
            if (plan is not null) await Produce("Sayfalar düzenleniyor", "düzenlenmiş", (s, t, _, _) => PdfTools.Reorganize(s, plan, t));
        }
    }

    private sealed class CompressForm : ToolForm
    {
        private readonly ComboBox _level;
        public CompressForm() : this(Combo([(CompressionLevel.Light, "Hafif – en iyi kalite"), (CompressionLevel.Balanced, "Dengeli (önerilen)"), (CompressionLevel.Strong, "Güçlü – en küçük dosya")], CompressionLevel.Balanced)) { }
        private CompressForm(ComboBox level) : base("PDF sıkıştır", "Kazanç, belgedeki görsellerin büyüklüğüne bağlıdır.", "Sıkıştır", () => Stack(H2("Düzey"), Field("Sıkıştırma düzeyi", level, "Metin ve çizimler hiçbir düzeyde bozulmaz; yalnızca fotoğraf türü görseller yeniden sıkıştırılır."))) => _level = level;

        protected override async Task RunAsync()
        {
            var level = Selected<CompressionLevel>(_level);
            CompressionResult? r = null;
            await Produce("PDF sıkıştırılıyor", "sıkıştırılmış", (s, t, p, ct) => { r = PdfCompressor.Compress(s, level, t, p, ct); if (r is null) throw new DocuMindException("Bu PDF daha fazla küçültülemiyor; dosya oluşturulmadı."); },
                () => $"{FileFormats.SizeText(r!.Before)} → {FileFormats.SizeText(r.After)} (%{r.SavedPercent:0} daha küçük)");
        }
    }

    private sealed class WatermarkForm : ToolForm
    {
        private readonly PdfForms.WatermarkFields _fields;
        public WatermarkForm() : this(new PdfForms.WatermarkFields()) { }
        private WatermarkForm(PdfForms.WatermarkFields f) : base("Filigran ekle", "Metin, belgenin tüm sayfalarına yarı saydam olarak basılır.", "Filigran ekle", () => Stack(H2("Filigran"), f)) => _fields = f;
        protected override async Task RunAsync()
        {
            if (_fields.Options is not { } o) { Ui.Info("Filigran metnini yazın."); return; }
            await Produce("Filigran ekleniyor", "filigranlı", (s, t, _, _) => PdfTools.Watermark(s, o, t));
        }
    }

    private sealed class ProtectForm : ToolForm
    {
        private readonly PasswordBox _user, _again, _owner;
        private readonly CheckBox _print, _copy, _edit;
        public ProtectForm() : this(new(), new(), new(), new CheckBox { Content = "Yazdırmaya izin ver", IsChecked = true }, new CheckBox { Content = "Metin kopyalamaya izin ver", IsChecked = true }, new CheckBox { Content = "Düzenlemeye izin ver", IsChecked = true }) { }
        private ProtectForm(PasswordBox user, PasswordBox again, PasswordBox owner, CheckBox print, CheckBox copy, CheckBox edit) : base("Parola koy", "PDF, AES-256 ile şifrelenir. Parolayı unutursanız belge kurtarılamaz.", "Şifrele", () =>
        {
            foreach (var c in new[] { print, copy, edit }) c.Margin = new Thickness(0, 0, 0, 12);
            return Stack(H2("Parola"), Field("Açma parolası", user, "En az 4 karakter; 12 ve üzeri önerilir."), Field("Açma parolası (yeniden)", again), H2("İzinler"), print, copy, edit,
                Field("İzin parolası", owner, "Yalnızca bir izni kapatırsanız gerekir. Bu parolayla açan kişi her şeyi yapabilir."));
        }) => (_user, _again, _owner, _print, _copy, _edit) = (user, again, owner, print, copy, edit);

        protected override async Task RunAsync()
        {
            if (_user.Password != _again.Password) { Ui.Error("Parolalar birbirinden farklı."); return; }
            var (u, o, p, c, e) = (_user.Password, _owner.Password, _print.IsChecked == true, _copy.IsChecked == true, _edit.IsChecked == true);
            if (u.Length < 4) { Ui.Error("Parola en az 4 karakter olmalı."); return; }
            await Produce("PDF şifreleniyor", "parolalı", (s, t, _, _) => PdfTools.Protect(s, u, o, p, c, e, t));
        }
    }

    private sealed class UnlockForm() : ToolForm("Parolayı kaldır", "Yalnızca parolasını bildiğiniz belgelerde çalışır; parola kırma özelliği yoktur.", "Parolasız kopya oluştur", () => Stack(H2("Yetki"), Body("Dosyayı seçtiğinizde parolası sorulur. Belgede kısıtlama varsa izin (sahip) parolasını girmeniz gerekir.", 12)))
    {
        protected override Task RunAsync() => Produce("Parola kaldırılıyor", "parolasız", (s, t, _, _) => PdfTools.Unprotect(s, t));
    }
}

public static class PdfForms
{
    public sealed class WatermarkFields : StackPanel
    {
        private readonly TextBox _text = new() { Text = "TASLAK", MaxLength = 200 };
        private readonly Slider _size = new() { Minimum = 14, Maximum = 120, Value = 64 }, _opacity = new() { Minimum = 0.05, Maximum = 0.8, Value = 0.18 };
        private readonly ComboBox _position = new() { ItemsSource = new[] { "Çapraz", "Ortada", "Üstte", "Altta" }, SelectedIndex = 0 }, _color = new() { ItemsSource = Colors.Select(c => c.Name).ToList(), SelectedIndex = 0 };
        private static readonly (string Name, string Hex)[] Colors = [("Kırmızı", "#C0392B"), ("Gri", "#6B7280"), ("Mavi", "#1D4ED8"), ("Yeşil", "#15803D"), ("Siyah", "#000000")];

        public WatermarkFields()
        {
            void Add(string label, UIElement e) { Children.Add(new TextBlock { Text = label, Style = Ui.Style("Label") }); ((FrameworkElement)e).Margin = new Thickness(0, 0, 0, 14); Children.Add(e); }
            Add("Metin", _text);
            Add("Konum", _position);
            Add("Renk", _color);
            Add("Boyut", _size);
            Add("Görünürlük", _opacity);
        }

        public WatermarkOptions? Options => string.IsNullOrWhiteSpace(_text.Text) ? null : new WatermarkOptions(_text.Text)
        {
            FontSize = _size.Value, Opacity = _opacity.Value, Color = Colors[Math.Max(0, _color.SelectedIndex)].Hex, Position = (WatermarkPosition)Math.Max(0, _position.SelectedIndex)
        };
    }

    public static WatermarkOptions? AskWatermark()
    {
        var f = new WatermarkFields();
        var d = new DialogShell("Filigran ekle", f);
        d.AddCancel();
        d.AddButton("Ekle", "Primary", () => f.Options is not null, true);
        return d.ShowDialog() == true ? f.Options : null;
    }
}

/// <summary>Modal page board: select, delete, rotate and reorder (buttons or drag and drop).</summary>
public static class PageOrganizer
{
    private sealed class Item(int source) { public int Source { get; } = source; public int Rotation { get; set; } }

    public static IReadOnlyList<PagePlan>? Show(PdfFile pdf)
    {
        const double size = 132;
        var items = Enumerable.Range(0, pdf.PageCount).Select(i => new Item(i)).ToList();
        var list = new ListBox { SelectionMode = SelectionMode.Extended, Height = Math.Clamp(SystemParameters.WorkArea.Height - 330, 300, 620), AllowDrop = true, Background = Ui.Brush("Bg") };
        list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        var info = new TextBlock { Style = Ui.Style("Small"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        var thumbs = new Dictionary<int, PageThumb>();

        ListBoxItem Make(Item it, int position)
        {
            if (!thumbs.TryGetValue(it.Source, out var t))
            {
                var s = pdf.GetPageSize(it.Source);
                var w = s.Width >= s.Height ? size : size * s.Width / s.Height;
                thumbs[it.Source] = t = new PageThumb(it.Source, w, s.Height / s.Width, p => { var r = pdf.Render(p, 1.6 * w / s.Width); return (r.Bgra, r.Width, r.Height); });
            }
            if (t.Parent is Grid old) old.Children.Remove(t);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            t.RenderTransformOrigin = new Point(.5, .5);
            t.RenderTransform = new System.Windows.Media.RotateTransform(it.Rotation);
            var label = position + 1 == it.Source + 1 ? $"{position + 1}" : $"{position + 1}  (eski {it.Source + 1})";
            return new ListBoxItem { Tag = it, Padding = new Thickness(10), Content = new StackPanel { Children = { new Grid { Width = size + 6, Height = size + 6, Children = { t } }, new TextBlock { Text = label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) } } } };
        }
        void Fill(IEnumerable<Item>? select = null)
        {
            var chosen = select?.ToHashSet() ?? [];
            list.Items.Clear();
            for (var i = 0; i < items.Count; i++)
            {
                var c = Make(items[i], i);
                c.IsSelected = chosen.Contains(items[i]);
                list.Items.Add(c);
            }
            info.Text = $"{items.Count} sayfa · {pdf.PageCount - items.Count} silindi";
        }
        List<Item> Chosen() => list.SelectedItems.Cast<ListBoxItem>().Select(c => (Item)c.Tag).OrderBy(items.IndexOf).ToList();
        void Act(Action<List<Item>> run)
        {
            var c = Chosen();
            if (c.Count == 0) { info.Text = "Önce sayfa seçin (Ctrl ya da Shift ile birden çok)."; return; }
            run(c);
            Fill(c.Where(items.Contains));
        }
        void Step(int d) => Act(c =>
        {
            foreach (var it in d < 0 ? c : Enumerable.Reverse(c))
            {
                int from = items.IndexOf(it), to = from + d;
                if (to < 0 || to >= items.Count || c.Contains(items[to])) continue;
                items.RemoveAt(from);
                items.Insert(to, it);
            }
        });
        Button B(string icon, string text, Action run)
        {
            var b = new Button { Style = Ui.Style("Ghost"), Content = Ui.IconText(icon, text, 15) };
            b.Click += (_, _) => run();
            return b;
        }
        var bar = new WrapPanel
        {
            Margin = new Thickness(-10, 0, 0, 10),
            Children =
            {
                B("RotateLeft", "Sola döndür", () => Act(c => c.ForEach(i => i.Rotation -= 90))), B("RotateRight", "Sağa döndür", () => Act(c => c.ForEach(i => i.Rotation += 90))), B("ArrowLeft", "Başa doğru al", () => Step(-1)), B("ArrowRight", "Sona doğru al", () => Step(1)),
                B("Trash", "Sil", () => { if (Chosen().Count >= items.Count) info.Text = "Belgede en az bir sayfa kalmalı."; else Act(c => c.ForEach(i => items.Remove(i))); }),
                B("Undo", "Sıfırla", () => { items = Enumerable.Range(0, pdf.PageCount).Select(i => new Item(i)).ToList(); Fill(); }), info
            }
        };

        // Drag and drop moves the selected pages in front of the page they are dropped on.
        Point? start = null;
        list.PreviewMouseLeftButtonDown += (_, e) => start = Hit(e.OriginalSource) is { IsSelected: true } ? e.GetPosition(list) : null;
        list.PreviewMouseMove += (_, e) =>
        {
            if (start is not { } p || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(list) - p).Length < 8) return;
            start = null;
            DragDrop.DoDragDrop(list, new DataObject("documind-pages", true), DragDropEffects.Move);
        };
        list.Drop += (_, e) =>
        {
            if (!e.Data.GetDataPresent("documind-pages")) return;
            e.Handled = true;
            var target = Hit(e.OriginalSource)?.Tag as Item;
            var moving = Chosen();
            if (target is not null && moving.Contains(target)) return;
            items.RemoveAll(moving.Contains);
            items.InsertRange(target is null ? items.Count : items.IndexOf(target), moving);
            Fill(moving);
        };
        static ListBoxItem? Hit(object source)
        {
            for (var d = source as DependencyObject; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d)) if (d is ListBoxItem i) return i;
            return null;
        }

        Fill();
        var dialog = new DialogShell("Sayfaları düzenle", new StackPanel { Children = { bar, new Border { Child = list, CornerRadius = new CornerRadius(10), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(1) } } }, Math.Clamp(SystemParameters.WorkArea.Width - 200, 760, 1100));
        dialog.AddCancel();
        dialog.AddButton("Uygula", "Primary", () => true);
        if (dialog.ShowDialog() != true) return null;
        var plan = items.Select(i => new PagePlan(i.Source, ((i.Rotation % 360) + 360) % 360)).ToList();
        return plan.Count == pdf.PageCount && plan.Select((p, i) => p.SourcePage == i && p.ExtraRotation == 0).All(x => x) ? null : plan;
    }
}

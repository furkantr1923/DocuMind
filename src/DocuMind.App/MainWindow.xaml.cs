using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DocuMind.App.Controls;
using DocuMind.App.Pages;
using DocuMind.App.Services;
using DocuMind.App.Viewers;
using DocuMind.Core.Common;
using DocuMind.Core.Data;

namespace DocuMind.App;

public partial class MainWindow : Window
{
    private sealed record Tab(DocumentView View, Border Header, TextBlock Text, Border Dot);

    private static readonly (string Key, string Icon, string Text)[] NavItems =
    [
        ("home", "Home", "Gösterge paneli"), ("files", "Folder", "Belgelerim"), ("pdf", "Tools", "PDF araçları"), ("office", "Office", "Office çalışma alanı"),
        ("convert", "Convert", "Dosya dönüştürücü"), ("ocr", "Ocr", "OCR (metin tanıma)"), ("ai", "Ai", "Yapay zekâ asistanı"), ("settings", "Settings", "Ayarlar"), ("about", "Info", "DocuMind hakkında")
    ];

    private readonly Dictionary<string, PageBase> _pages = [];
    private readonly Dictionary<string, RadioButton> _nav = [];
    private readonly List<Tab> _tabs = [];
    private readonly Border _pageTab;
    private readonly TextBlock _pageTabText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _save, _saveAs, _print, _pdf, _ai;
    private string _page = "";
    private Tab? _active;

    public DocumentView? ActiveDocument => _active?.View;
    public IEnumerable<DocumentView> OpenDocuments => _tabs.Select(t => t.View);

    public MainWindow()
    {
        InitializeComponent();
        foreach (var (key, icon, text) in NavItems)
        {
            var b = new RadioButton { Content = text, Tag = icon, Style = Ui.Style("Nav"), GroupName = "nav" };
            b.Click += (_, _) => Navigate(key);
            _nav[key] = b;
            (key is "settings" or "about" ? NavBottom : NavTop).Children.Add(b);
        }

        Button T(string icon, string tip, Action run)
        {
            var b = new Button { Content = new Icon { Kind = icon, Size = 17 }, ToolTip = tip, Style = Ui.Style("IconBtn") };
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            b.Click += (_, _) => run();
            TopTools.Children.Add(b);
            return b;
        }
        T("FolderOpen", "Dosya aç (Ctrl+O)", OpenWithDialog);
        Button fresh = null!;
        fresh = T("New", "Yeni belge", () => DropDown(fresh, NewMenu()));
        _save = T("Save", "Kaydet (Ctrl+S)", () => _ = ActiveDocument?.SaveAsync());
        _saveAs = T("SaveAs", "Farklı kaydet (Ctrl+Shift+S)", () => _ = ActiveDocument?.SaveAsAsync());
        _print = T("Print", "Yazdır (Ctrl+P)", () => ActiveDocument?.Print());
        _pdf = T("Pdf", "PDF olarak dışa aktar", () => _ = ExportPdf());
        _ai = T("Ai", "Bu belgeyi özetle", () => { if (ActiveDocument is { } d) ((AiPage)Navigate("ai")).UseDocument(d); });

        _pageTab = MakeTab(_pageTabText, null, "Home", null, () => Navigate(_page));
        Tabs.Children.Add(_pageTab);

        StateChanged += (_, _) =>
        {
            MaxIcon.Kind = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        };
        // After the window exists: maximising earlier can leave the content laid out for the normal size.
        if (Hub.Store.StartMaximized) Loaded += (_, _) => WindowState = WindowState.Maximized;

        void Key(Key k, ModifierKeys m, Action a) => InputBindings.Add(new KeyBinding(new Command(a), k, m));
        Key(System.Windows.Input.Key.O, ModifierKeys.Control, OpenWithDialog);
        Key(System.Windows.Input.Key.S, ModifierKeys.Control, () => _ = ActiveDocument?.SaveAsync());
        Key(System.Windows.Input.Key.S, ModifierKeys.Control | ModifierKeys.Shift, () => _ = ActiveDocument?.SaveAsAsync());
        Key(System.Windows.Input.Key.P, ModifierKeys.Control, () => ActiveDocument?.Print());
        Key(System.Windows.Input.Key.W, ModifierKeys.Control, () => { if (_active is { } t) _ = CloseTab(t); });
        Key(System.Windows.Input.Key.E, ModifierKeys.Control, () => { SearchBox.Focus(); SearchBox.SelectAll(); });
        Key(System.Windows.Input.Key.Tab, ModifierKeys.Control, NextTab);

        UpdateTools();
        Navigate(Hub.Store.StartPage == StartPage.MyDocuments ? "files" : "home");
    }

    private sealed class Command(Action run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? p) => true;
        public void Execute(object? p) => run();
    }

    // ---- pages ----------------------------------------------------------------------------------------------------

    public PageBase Navigate(string key)
    {
        if (!_pages.TryGetValue(key, out var page))
            _pages[key] = page = key switch
            {
                "files" => new FilesPage(), "pdf" => new PdfToolsPage(), "office" => new OfficePage(), "convert" => new ConvertPage(), "ocr" => new OcrPage(),
                "ai" => new AiPage(), "settings" => new SettingsPage(), "about" => new AboutPage(), _ => new HomePage()
            };
        _page = key;
        _active = null;
        _nav[key].IsChecked = true;
        _pageTabText.Text = NavItems.First(n => n.Key == key).Text;
        Show(page);
        _pageTab.BringIntoView();
        page.Entered();
        return page;
    }

    public T Navigate<T>(string key) where T : PageBase => (T)Navigate(key);

    private void Show(UIElement view)
    {
        Host.Children.Clear();
        Host.Children.Add(view);
        if (Ui.Animate) view.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)));
        MarkTabs();
        UpdateTools();
    }

    // ---- documents ------------------------------------------------------------------------------------------------

    public void OpenAtStart(string[] files)
    {
        if (files.Length > 0) _ = OpenFiles(files);
        else if (Hub.Store.StartPage == StartPage.LastDocuments) _ = OpenFiles(Hub.Store.Recents(3).Select(r => r.Path).Where(File.Exists).Reverse());
    }

    public void Activate(IReadOnlyList<string> files)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (files.Count > 0) _ = OpenFiles(files);
    }

    private void OpenWithDialog() => _ = OpenFiles(Ui.PickFiles("Dosya aç", Ui.AllFilter));

    public async Task OpenFiles(IEnumerable<string> files)
    {
        foreach (var f in files.ToList()) await OpenFile(f);
    }

    public async Task<DocumentView?> OpenFile(string path)
    {
        if (Directory.Exists(path)) { Navigate<FilesPage>("files").Go(path); return null; }
        if (!File.Exists(path))
        {
            Ui.Error("Dosya bulunamadı. Taşınmış veya silinmiş olabilir.");
            Hub.Store.RemoveRecent(path);
            return null;
        }
        if (_tabs.FirstOrDefault(t => t.View.FilePath is { } p && SafePaths.Same(p, path)) is { } open) { Select(open); return open.View; }

        DocumentView? view = FileFormats.CategoryOf(path) switch
        {
            FileCategory.Pdf => new PdfView(),
            FileCategory.Word => new WordView(),
            FileCategory.Excel => new SheetView(),
            FileCategory.PowerPoint => new SlidesView(),
            FileCategory.Text => Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase) ? new SheetView() : new TextView(),
            FileCategory.Image => new ImageView(),
            FileCategory.Archive => new ArchiveView(),
            _ => null
        };
        if (view is null || !Hub.Store.OpenInTab)
        {
            if (view is not null || Hub.Store.OpenUnsupportedExternally && Ask.Confirm("Başka programda açılsın mı?", $"DocuMind “{Path.GetExtension(path)}” dosyalarını görüntüleyemiyor. Windows'taki varsayılan programla açılsın mı?", "Aç")) Ui.OpenExternally(path);
            else if (view is null) Ui.Info("Bu dosya türü desteklenmiyor.");
            return null;
        }
        if (!await Ui.Run($"Açılıyor: {Path.GetFileName(path)}", async (_, _) => await view.LoadAsync(path)))
        {
            view.Close();
            return null;
        }
        Hub.Store.AddRecent(path);
        AddTab(view);
        return view;
    }

    public void AddTab(DocumentView view)
    {
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 190, TextTrimming = TextTrimming.CharacterEllipsis };
        var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Ui.Brush("Accent"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, ToolTip = "Kaydedilmemiş değişiklik var" };
        Tab tab = null!;
        var header = MakeTab(text, dot, Ui.IconOf(view.Category), Ui.ColorOf(view.Category), () => Select(tab), () => _ = CloseTab(tab));
        tab = new Tab(view, header, text, dot);
        _tabs.Add(tab);
        Tabs.Children.Add(header);
        view.StateChanged += () => RefreshTab(tab);
        header.ContextMenu = new ContextMenu();
        header.ContextMenuOpening += (_, _) =>
        {
            header.ContextMenu.Items.Clear();
            header.ContextMenu.Items.Add(Ui.Item("Close", "Sekmeyi kapat", () => _ = CloseTab(tab)));
            header.ContextMenu.Items.Add(Ui.Item("Close", "Diğer sekmeleri kapat", async () => { foreach (var t in _tabs.Where(t => t != tab).ToList()) if (!await CloseTab(t)) return; }));
            header.ContextMenu.Items.Add(new Separator());
            header.ContextMenu.Items.Add(Ui.Item("FolderOpen", "Klasörde göster", () => Ui.ShowInFolder(view.FilePath!), view.FilePath is not null));
            header.ContextMenu.Items.Add(Ui.Item("Copy", "Dosya yolunu kopyala", () => Ui.CopyText(view.FilePath!), view.FilePath is not null));
            header.ContextMenu.Items.Add(Ui.Item("Star", view.FilePath is not null && Hub.Store.IsFavorite(view.FilePath) ? "Sık kullanılanlardan çıkar" : "Sık kullanılanlara ekle", () => Hub.Store.ToggleFavorite(view.FilePath!), view.FilePath is not null));
        };
        RefreshTab(tab);
        Select(tab);
    }

    private void RefreshTab(Tab t)
    {
        t.Text.Text = t.View.Title;
        t.Header.ToolTip = t.View.FilePath ?? t.View.Title;
        t.Dot.Visibility = t.View.IsModified ? Visibility.Visible : Visibility.Collapsed;
        UpdateTools();
    }

    private void Select(Tab t)
    {
        _active = t;
        foreach (var n in _nav.Values) n.IsChecked = false;
        Show(t.View);
        t.Header.BringIntoView();
    }

    private void NextTab()
    {
        if (_tabs.Count == 0) return;
        var i = _active is null ? 0 : _tabs.IndexOf(_active) + 1;
        if (i >= _tabs.Count) Navigate(_page);
        else Select(_tabs[i]);
    }

    public Task<bool> CloseDocument(DocumentView v, bool ask = true) => _tabs.FirstOrDefault(t => t.View == v) is { } t ? CloseTab(t, ask) : Task.FromResult(true);

    private async Task<bool> CloseTab(Tab t, bool ask = true)
    {
        if (ask && t.View.IsModified)
        {
            Select(t);
            switch (Ask.SaveChanges(t.View.Title))
            {
                case null: return false;
                case true when !await t.View.SaveAsync(): return false;
            }
        }
        var i = _tabs.IndexOf(t);
        _tabs.Remove(t);
        Tabs.Children.Remove(t.Header);
        if (_active == t)
        {
            if (_tabs.Count > 0) Select(_tabs[Math.Min(i, _tabs.Count - 1)]);
            else Navigate(_page);
        }
        else MarkTabs();
        t.View.Close();
        return true;
    }

    private Border MakeTab(TextBlock text, Border? dot, string icon, Brush? color, Action select, Action? close = null)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = new Icon { Kind = icon, Size = 15, Margin = new Thickness(0, 0, 8, 0) };
        if (color is not null) ic.Foreground = color;
        panel.Children.Add(ic);
        panel.Children.Add(text);
        if (dot is not null) panel.Children.Add(dot);
        if (close is not null)
        {
            var b = new Button { Style = Ui.Style("IconBtn"), Width = 22, Height = 22, Margin = new Thickness(8, 0, -5, 0), Content = new Icon { Kind = "Close", Size = 12 }, ToolTip = "Sekmeyi kapat (Ctrl+W)" };
            b.Click += (_, _) => close();
            panel.Children.Add(b);
        }
        var h = new Border { Child = panel, Padding = new Thickness(13, 0, 13, 0), Height = 38, Cursor = Cursors.Hand, Background = Brushes.Transparent, BorderThickness = new Thickness(0, 0, 0, 2) };
        h.MouseLeftButtonDown += (_, _) => select();
        h.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) close?.Invoke(); };
        return h;
    }

    private void MarkTabs()
    {
        TabBar.Visibility = _tabs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        void Mark(Border h, bool on)
        {
            h.BorderBrush = on ? Ui.Brush("Accent") : Brushes.Transparent;
            h.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, Ui.Brush(on ? "Text" : "Muted"));
        }
        Mark(_pageTab, _active is null);
        foreach (var t in _tabs) Mark(t.Header, t == _active);
    }

    private void UpdateTools()
    {
        var d = ActiveDocument;
        _save.IsEnabled = d is { CanSave: true } && (d.IsModified || d.FilePath is null);
        _saveAs.IsEnabled = d is { CanSave: true };
        _print.IsEnabled = d is { CanPrint: true };
        _pdf.IsEnabled = d is { CanExportPdf: true } and not PdfView;
        _ai.IsEnabled = d is not null and not (ImageView or ArchiveView);
    }

    private ContextMenu NewMenu() => new()
    {
        Items =
        {
            Ui.Item("Word", "Word belgesi (DOCX)", () => AddTab(WordView.CreateNew())), Ui.Item("Excel", "Excel çalışma kitabı (XLSX)", () => AddTab(SheetView.CreateNew())),
            Ui.Item("Code", "Metin dosyası (TXT)", () => AddTab(TextView.CreateNew()))
        }
    };

    private static void DropDown(Button anchor, ContextMenu menu)
    {
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async Task ExportPdf()
    {
        if (ActiveDocument is not { FilePath: { } path } d) return;
        var target = Ui.PickSave("PDF olarak dışa aktar", Path.Combine(Ui.OutputFolder(), Path.GetFileNameWithoutExtension(path) + ".pdf"), Ui.PdfFilter);
        if (target is null) return;
        if (await Ui.Run("PDF oluşturuluyor", async (_, ct) =>
            {
                var pdf = await d.ToPdfAsync(ct);
                await Task.Run(() => SafePaths.WriteAtomically(target, t => File.Copy(pdf.Path, t, true)), ct);
            })) Ui.Saved("PDF oluşturuldu: " + Path.GetFileName(target), target);
    }

    // ---- busy panel and notifications -----------------------------------------------------------------------------

    private readonly List<BusyPanel> _busy = [];

    public BusyPanel BeginBusy(string title, CancellationTokenSource cancel)
    {
        var p = new BusyPanel(title, cancel);
        _busy.Add(p);
        BusyLayer.Child = p;
        BusyLayer.Visibility = Visibility.Visible;
        return p;
    }

    public void EndBusy(BusyPanel p)
    {
        _busy.Remove(p);
        BusyLayer.Child = _busy.LastOrDefault();
        if (_busy.Count == 0) BusyLayer.Visibility = Visibility.Collapsed;
    }

    public void Toast(string kind, string text, string? action, Action? run)
    {
        var color = Ui.Brush(kind == "Error" ? "Danger" : kind == "Success" ? "Success" : "InfoBrush");
        var card = new Border { Background = Ui.Brush("Raised"), BorderBrush = Ui.Brush("LineStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 8, 10), Margin = new Thickness(0, 10, 0, 0) };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(kind == "Error" ? 10 : 6) };
        void Remove() { timer.Stop(); Toasts.Items.Remove(card); }
        var close = new Button { Style = Ui.Style("IconBtn"), Width = 26, Height = 26, Content = new Icon { Kind = "Close", Size = 13 }, VerticalAlignment = VerticalAlignment.Top, ToolTip = "Kapat" };
        close.Click += (_, _) => Remove();
        var body = new StackPanel { Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 19, MaxHeight = 160 } }, VerticalAlignment = VerticalAlignment.Center };
        if (action is not null)
        {
            var b = new Button { Content = action, Style = Ui.Style("Ghost"), Foreground = Ui.Brush("Accent"), Height = 28, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) };
            b.Click += (_, _) => { Remove(); run?.Invoke(); };
            body.Children.Add(b);
        }
        var icon = new Icon { Kind = kind, Size = 18, Foreground = color, Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        card.Child = new DockPanel { Children = { icon, close, body } };
        card.MouseEnter += (_, _) => timer.Stop();
        card.MouseLeave += (_, _) => timer.Start();
        timer.Tick += (_, _) => Remove();
        timer.Start();
        while (Toasts.Items.Count >= 4) Toasts.Items.RemoveAt(0);
        Toasts.Items.Add(card);
        if (Ui.Animate) card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    public void ClearToasts() => Toasts.Items.Clear();
    public int ToastCount => Toasts.Items.Count;

    // ---- window events --------------------------------------------------------------------------------------------

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SearchBox.Text.Trim().Length > 0) Navigate<FilesPage>("files").Search(SearchBox.Text.Trim());
        else if (e.Key == Key.Escape) SearchBox.Clear();
    }

    private void TabWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnDragEnter(DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop) && !e.Handled) DropHint.Visibility = Visibility.Visible; }
    protected override void OnDragLeave(DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;
    protected override void OnDrop(DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        e.Handled = true;
        // Tool pages take dropped files as input; everywhere else they open in tabs.
        if (_active is null && _pages[_page].AcceptFiles(files)) return;
        _ = OpenFiles(files);
    }

    private bool _closing;

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closing) return;
        if (_busy.Count > 0 && !Ask.Confirm("İşlem sürüyor", "Devam eden bir işlem var. İptal edilip çıkılsın mı?", "Çık", true)) { e.Cancel = true; return; }
        if (!_tabs.Any(t => t.View.IsModified)) { foreach (var t in _tabs) t.View.Close(); return; }
        e.Cancel = true;
        await Task.Yield(); // a window cannot be closed again from inside its own Closing event
        foreach (var t in _tabs.ToList()) if (!await CloseTab(t)) return;
        _closing = true;
        Close();
    }
}

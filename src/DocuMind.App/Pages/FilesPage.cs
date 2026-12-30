using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.Core.Common;
using DocuMind.Core.Files;

namespace DocuMind.App.Pages;

/// <summary>Simple file manager with on-demand search. Nothing is indexed.</summary>
public sealed class FilesPage : PageBase
{
    public sealed record Line(FileItem Item)
    {
        public string Icon => Item.IsFolder ? "Folder" : Ui.IconOf(Item.Category);
        public System.Windows.Media.Brush Color => Item.IsFolder ? Ui.Brush("KindFolder") : Ui.ColorOf(Item.Category);
        public string Name => Item.Name;
        public string Type => Item.TypeName;
        public string Size => Item.IsFolder ? "" : FileFormats.SizeText(Item.Size);
        public string Modified => Item.Modified.ToString("dd.MM.yyyy HH:mm");
        public string Folder => System.IO.Path.GetDirectoryName(Item.Path) ?? "";
    }

    private readonly DataGrid _grid = new() { IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended, GridLinesVisibility = DataGridGridLinesVisibility.None, RowHeight = 38, Background = Ui.Brush("Bg"), AllowDrop = false };
    private readonly WrapPanel _crumbs = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _places = new();
    private readonly TextBlock _status = new() { Foreground = Ui.Brush("Muted"), FontSize = 12, Margin = new Thickness(16, 8, 16, 8) };
    private readonly ComboBox _filter;
    private readonly ContentControl _empty = new() { Focusable = false };
    private readonly DataGridColumn _folderColumn;
    private readonly Button _back;
    private readonly Stack<string> _history = new();
    private readonly TextBox _query = new() { Tag = "Bu klasörde ve altında ara", Width = 230, MinHeight = 34, Height = 34, Padding = new Thickness(9, 6, 9, 6) };
    private CancellationTokenSource _work = new();
    private List<FileItem> _items = [];
    private string _folder = "";
    private bool _searching;
    private string _sort = "Name";
    private bool _descending;
    private (List<string> Paths, bool Cut) _clip = ([], false);

    public FilesPage()
    {
        _filter = Combo<FileCategory?>([(null, "Tüm türler"), (FileCategory.Pdf, "PDF"), (FileCategory.Word, "Word"), (FileCategory.Excel, "Excel"), (FileCategory.PowerPoint, "PowerPoint"), (FileCategory.Text, "Metin ve veri"), (FileCategory.Image, "Görsel"), (FileCategory.Archive, "Arşiv")], null, _ => Refilter());
        _filter.Width = 150;
        _filter.Height = 34;
        _filter.ToolTip = "Dosya türüne göre süz";

        var name = new DataGridTemplateColumn
        {
            Header = "Ad", Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 200, SortMemberPath = "Name",
            CellTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:c="clr-namespace:DocuMind.App.Controls;assembly=DocuMind">
                  <DockPanel><c:Icon Kind="{Binding Icon}" Size="18" Foreground="{Binding Color}" Margin="0,0,12,0"/><TextBlock Text="{Binding Name}" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/></DockPanel>
                </DataTemplate>
                """)
        };
        _grid.Columns.Add(name);
        DataGridTextColumn Col(string header, string path, double width)
        {
            var style = new Style(typeof(TextBlock)) { Setters = { new Setter(TextBlock.ForegroundProperty, Ui.Brush("Muted")), new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis) } };
            var c = new DataGridTextColumn { Header = header, Binding = new Binding(path), Width = width, SortMemberPath = path, ElementStyle = style };
            _grid.Columns.Add(c);
            return c;
        }
        _folderColumn = Col("Konum", "Folder", 260);
        Col("Değiştirilme", "Modified", 145);
        Col("Tür", "Type", 185);
        Col("Boyut", "Size", 90);
        _folderColumn.Visibility = Visibility.Collapsed;
        name.SortDirection = ListSortDirection.Ascending;

        _grid.Sorting += (_, e) =>
        {
            e.Handled = true;
            _descending = _sort == e.Column.SortMemberPath && !_descending;
            _sort = e.Column.SortMemberPath;
            foreach (var c in _grid.Columns) c.SortDirection = null;
            e.Column.SortDirection = _descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            Refilter();
        };
        _grid.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Line l }) Open(l.Item); };
        _grid.PreviewKeyDown += OnKey;
        _grid.ContextMenu = new ContextMenu();
        _grid.ContextMenuOpening += (_, e) => BuildMenu(_grid.ContextMenu.Items);
        _query.KeyDown += (_, e) => { if (e.Key == Key.Enter) Search(_query.Text.Trim()); else if (e.Key == Key.Escape) { _query.Clear(); Go(_folder); } };

        Button Small(string icon, string tip, Action run)
        {
            var b = new Button { Style = Ui.Style("IconBtn"), Content = new Icon { Kind = icon, Size = 17 }, ToolTip = tip };
            b.Click += (_, _) => run();
            return b;
        }
        _back = Small("ArrowLeft", "Geri (Backspace)", Back);
        var right = Row(_query, Gap(_filter, 8), Gap(Small("FolderPlus", "Yeni klasör", NewFolder), 4), Small("Refresh", "Yenile (F5)", () => Go(_folder)));
        DockPanel.SetDock(right, Dock.Right);
        var left = Row(_back, Small("ArrowUp", "Üst klasör", Up));
        DockPanel.SetDock(left, Dock.Left);
        var bar = new Border { Padding = new Thickness(12, 8, 12, 8), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(0, 0, 0, 1), Background = Ui.Brush("Panel"), Child = new DockPanel { Children = { right, left, _crumbs } } };
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        var side = new Border { Width = 200, Background = Ui.Brush("Bg"), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(0, 0, 1, 0), Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _places, Padding = new Thickness(10, 12, 10, 12) } };
        DockPanel.SetDock(side, Dock.Left);
        Content = new DockPanel { Children = { bar, side, _status, new Grid { Children = { _grid, _empty } } } };
    }

    public override void Entered()
    {
        ShowPlaces();
        if (_folder.Length == 0) Go(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        else if (!_searching) Go(_folder);
    }

    private void ShowPlaces()
    {
        _places.Children.Clear();
        void Place(string icon, string text, string path)
        {
            if (path.Length == 0 || !Directory.Exists(path)) return;
            var b = new Button { Style = Ui.Style("Ghost"), HorizontalContentAlignment = HorizontalAlignment.Left, Content = Ui.IconText(icon, text), ToolTip = path, Height = 34 };
            b.Click += (_, _) => Go(path);
            _places.Children.Add(b);
        }
        TextBlock Head(string t) => new() { Text = t, Style = Ui.Style("Small"), Margin = new Thickness(10, 12, 0, 6) };
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _places.Children.Add(Gap(Head("Klasörler"), 10, 0, 0, 6));
        Place("File", "Belgeler", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Place("Home", "Masaüstü", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Place("Download", "İndirilenler", Path.Combine(profile, "Downloads"));
        Place("Image", "Resimler", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        Place("Save", "DocuMind çıktıları", Hub.Store.OutputFolder);
        var favorites = Hub.Store.Favorites().Where(f => f.IsFolder).ToList();
        if (favorites.Count > 0) _places.Children.Add(Head("Sık kullanılanlar"));
        foreach (var f in favorites) Place("Star", Path.GetFileName(f.Path), f.Path);
        _places.Children.Add(Head("Sürücüler"));
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.IsReady) Place("Database", $"{(d.VolumeLabel.Length > 0 ? d.VolumeLabel : "Yerel disk")} ({d.Name.TrimEnd('\\')})", d.Name); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // ---- navigation and search ------------------------------------------------------------------------------------

    public async void Go(string folder)
    {
        _work.Cancel();
        _work = new CancellationTokenSource();
        var ct = _work.Token;
        try
        {
            var full = Path.GetFullPath(folder);
            var items = await Task.Run(() => FileManager.List(full), ct);
            if (ct.IsCancellationRequested) return;
            if (_folder.Length > 0 && _folder != full) _history.Push(_folder);
            _folder = full;
            _searching = false;
            _folderColumn.Visibility = Visibility.Collapsed;
            _items = items;
            ShowCrumbs();
            Refilter();
        }
        catch (OperationCanceledException) { } // a newer folder or search took over
        catch (Exception e) { Ui.Error(e, "Klasör açılamadı"); }
    }

    private void ShowCrumbs()
    {
        _crumbs.Children.Clear();
        _back.IsEnabled = _history.Count > 0;
        var parts = new List<DirectoryInfo>();
        for (var d = new DirectoryInfo(_folder); d is not null; d = d.Parent) parts.Insert(0, d);
        foreach (var d in parts.Count > 5 ? parts.TakeLast(5) : parts)
        {
            if (_crumbs.Children.Count > 0) _crumbs.Children.Add(new Icon { Kind = "Right", Size = 13, Foreground = Ui.Brush("Faint") });
            var b = new Button { Style = Ui.Style("Ghost"), Content = d.Name, Padding = new Thickness(7, 0, 7, 0), Height = 30, MaxWidth = 170 };
            b.Click += (_, _) => Go(d.FullName);
            _crumbs.Children.Add(b);
        }
    }

    private void Up() { if (Directory.GetParent(_folder) is { } p) Go(p.FullName); }
    private void Back()
    {
        if (_searching) { Go(_folder); return; }
        if (_history.Count == 0) return;
        var to = _history.Pop();
        _folder = "";
        Go(to);
    }

    public async void Search(string query)
    {
        if (_folder.Length == 0) _folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _query.Text = query;
        var category = Selected<FileCategory?>(_filter);
        if (query.Length == 0 && category is null) { Go(_folder); return; }
        _work.Cancel();
        _work = new CancellationTokenSource();
        var ct = _work.Token;
        _searching = true;
        _folderColumn.Visibility = Visibility.Visible;
        _items = [];
        ShowCrumbs();
        _back.IsEnabled = true;
        Refilter();
        _status.Text = $"“{_folder}” içinde aranıyor…";
        try
        {
            // Results are shown in batches while the walk continues, so the window never waits.
            var found = new List<FileItem>();
            var last = DateTime.UtcNow;
            var progress = new Progress<List<FileItem>>(l => { if (!ct.IsCancellationRequested) { _items = l; Refilter(true); } });
            await Task.Run(() =>
            {
                foreach (var f in FileManager.Search(_folder, query, category, ct))
                {
                    found.Add(f);
                    if ((DateTime.UtcNow - last).TotalMilliseconds < 300) continue;
                    last = DateTime.UtcNow;
                    ((IProgress<List<FileItem>>)progress).Report([.. found]);
                }
            }, ct);
            if (ct.IsCancellationRequested) return;
            _items = found;
            Refilter();
            _status.Text = found.Count >= FileManager.MaxResults ? $"İlk {FileManager.MaxResults:N0} sonuç gösteriliyor; aramayı daraltın." : $"{found.Count:N0} sonuç";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Ui.Error(e, "Arama"); }
    }

    private void Refilter() => Refilter(false);

    private void Refilter(bool partial)
    {
        var category = Selected<FileCategory?>(_filter);
        var list = _items.Where(i => category is null || !i.IsFolder && i.Category == category);
        Comparison<FileItem> by = _sort switch
        {
            "Size" => (a, b) => a.Size.CompareTo(b.Size),
            "Modified" => (a, b) => a.Modified.CompareTo(b.Modified),
            "Type" => (a, b) => string.Compare(a.TypeName, b.TypeName, StringComparison.CurrentCultureIgnoreCase),
            "Folder" => (a, b) => string.Compare(a.Path, b.Path, StringComparison.CurrentCultureIgnoreCase),
            _ => (a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase)
        };
        var sorted = list.ToList();
        sorted.Sort((a, b) => a.IsFolder != b.IsFolder ? b.IsFolder.CompareTo(a.IsFolder) : (_descending ? -1 : 1) * by(a, b));
        _grid.ItemsSource = sorted.ConvertAll(i => new Line(i));
        if (!partial && !_searching) _status.Text = $"{sorted.Count(i => i.IsFolder):N0} klasör, {sorted.Count(i => !i.IsFolder):N0} dosya · {FileFormats.SizeText(sorted.Sum(i => i.Size))}";
        _empty.Content = sorted.Count > 0 || partial ? null : _searching ? Empty("Search", "Sonuç bulunamadı", "Başka bir ad deneyin. “.pdf” yazarak yalnızca uzantıya göre de arayabilirsiniz.") : Empty("Folder", category is null ? "Bu klasör boş" : "Bu türde dosya yok", "Başka bir klasör seçin ya da süzgeci değiştirin.");
    }

    // ---- commands -------------------------------------------------------------------------------------------------

    private List<FileItem> Selection => _grid.SelectedItems.OfType<Line>().Select(l => l.Item).ToList();
    private void Open(FileItem i) { if (i.IsFolder) Go(i.Path); else _ = Ui.Main.OpenFile(i.Path); }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Enter: if (Selection is [var one, ..]) Open(one); break;
            case Key.Back: Back(); break;
            case Key.F5: Go(_folder); break;
            case Key.F2: Rename(); break;
            case Key.Delete: Delete(); break;
            case Key.C when ctrl: Take(false); break;
            case Key.X when ctrl: Take(true); break;
            case Key.V when ctrl: Paste(); break;
            default: e.Handled = false; break;
        }
    }

    private void BuildMenu(ItemCollection m)
    {
        m.Clear();
        var s = Selection;
        var one = s.Count == 1 ? s[0] : null;
        if (s.Count > 0)
        {
            m.Add(Ui.Item("FolderOpen", "Aç", () => { foreach (var i in s.Take(one is null ? 10 : 1)) Open(i); }));
            if (one is { IsFolder: false }) m.Add(Ui.Item("External", "Başka programla aç", () => Ui.OpenExternally(one.Path)));
            if (s.All(i => !i.IsFolder && Core.Conversion.Converter.TargetsFor(i.Path).Count > 0)) m.Add(Ui.Item("Convert", "Dönüştür", () => Ui.Main.Navigate<ConvertPage>("convert").AcceptFiles(s.Select(i => i.Path).ToList())));
            if (s.Count > 1 && s.All(i => i.Category == FileCategory.Pdf)) m.Add(Ui.Item("Merge", "PDF'leri birleştir", () => Ui.Main.Navigate<PdfToolsPage>("pdf").Open("merge", s.Select(i => i.Path).ToList())));
            m.Add(new Separator());
            m.Add(Ui.Item("Cut", "Kes", () => Take(true)));
            m.Add(Ui.Item("Copy", "Kopyala", () => Take(false)));
        }
        m.Add(Ui.Item("Paste", "Yapıştır", Paste, _clip.Paths.Count > 0 && !_searching));
        if (s.Count > 0)
        {
            m.Add(Ui.Item("Move", "Klasöre taşı…", () => _ = Transfer(s.Select(i => i.Path).ToList(), true, null)));
            m.Add(new Separator());
            m.Add(Ui.Item("Rename", "Yeniden adlandır", Rename, one is not null));
            m.Add(Ui.Item("Star", one is not null && Hub.Store.IsFavorite(one.Path) ? "Sık kullanılanlardan çıkar" : "Sık kullanılanlara ekle", () => { foreach (var i in s) Hub.Store.ToggleFavorite(i.Path); ShowPlaces(); }));
            m.Add(Ui.Item("Folder", "Windows Gezgini'nde göster", () => Ui.ShowInFolder(s[0].Path)));
            m.Add(new Separator());
            m.Add(Ui.Item("Trash", "Sil", Delete));
        }
        else m.Add(Ui.Item("FolderPlus", "Yeni klasör", NewFolder));
    }

    private void Take(bool cut)
    {
        var s = Selection;
        if (s.Count == 0) return;
        _clip = (s.Select(i => i.Path).ToList(), cut);
        Ui.Info($"{s.Count:N0} öğe {(cut ? "taşınmaya" : "kopyalanmaya")} hazır. Hedef klasörde “Yapıştır”ı seçin.");
    }

    private void Paste()
    {
        if (_clip.Paths.Count == 0 || _searching) return;
        _ = Transfer(_clip.Paths, _clip.Cut, _folder);
        if (_clip.Cut) _clip = ([], false);
    }

    private async Task Transfer(List<string> paths, bool move, string? target)
    {
        target ??= Ui.PickFolder("Hedef klasörü seçin", _folder);
        if (target is null) return;
        var done = 0;
        await Ui.Run(move ? "Taşınıyor" : "Kopyalanıyor", (p, ct) =>
        {
            foreach (var path in paths)
            {
                ct.ThrowIfCancellationRequested();
                var made = move ? FileManager.Move(path, target, ct) : FileManager.Copy(path, target, ct);
                if (move) Hub.Store.PathChanged(path, made);
                p.Report((double)++done / paths.Count);
            }
        });
        if (done == paths.Count) Ui.Success($"{done:N0} öğe {(move ? "taşındı" : "kopyalandı")}.");
        Go(_folder);
    }

    private void Rename()
    {
        if (Selection is not [var item]) return;
        var name = Ask.Text("Yeniden adlandır", "Yeni ad", item.Name, "Adlandır", validate: SafePaths.ValidateName);
        if (name is null || name == item.Name) return;
        if (!item.IsFolder && !Path.GetExtension(name).Equals(Path.GetExtension(item.Name), StringComparison.OrdinalIgnoreCase)
            && !Ask.Confirm("Uzantı değişsin mi?", "Dosya uzantısını değiştirirseniz dosya açılamayabilir.", "Değiştir")) return;
        if (Ui.Try("Yeniden adlandırılamadı", () => Hub.Store.PathChanged(item.Path, FileManager.Rename(item.Path, name)))) Go(_folder);
    }

    private void Delete()
    {
        var s = Selection;
        if (s.Count == 0) return;
        var what = s.Count == 1 ? $"“{s[0].Name}”" : $"{s.Count:N0} öğe";
        if (!Ask.Confirm("Geri Dönüşüm Kutusu'na taşınsın mı?", $"{what} Geri Dönüşüm Kutusu'na taşınacak.", "Sil", true)) return;
        Ui.Try("Silinemedi", () =>
        {
            foreach (var i in s)
            {
                Hub.Recycler.Recycle(i.Path);
                Hub.Store.PathChanged(i.Path, null);
            }
            Ui.Success($"{what} silindi.");
        });
        Go(_folder);
    }

    private void NewFolder()
    {
        if (_searching) return;
        if (Ask.Text("Yeni klasör", "Klasör adı", "Yeni klasör", "Oluştur", validate: SafePaths.ValidateName) is { } name && Ui.Try("Klasör oluşturulamadı", () => FileManager.CreateFolder(_folder, name))) Go(_folder);
    }
}

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.Core.Archives;
using DocuMind.Core.Common;
using DocuMind.Core.Documents;

namespace DocuMind.App.Viewers;

/// <summary>Editor for TXT, MD, HTML and XML; Markdown and HTML also have a preview.</summary>
public sealed class TextView : DocumentView
{
    private readonly TextBox _box = new()
    {
        AcceptsReturn = true, AcceptsTab = true, FontFamily = FlowBridge.Family("Consolas"), FontSize = 13.5, BorderThickness = new Thickness(0), Background = Ui.Brush("Bg"), Padding = new Thickness(18, 14, 18, 14),
        VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap, UndoLimit = 500
    };
    private readonly ContentControl _preview = new() { Visibility = Visibility.Collapsed, Focusable = false };
    private readonly TextBlock _status = new() { Foreground = Ui.Brush("Muted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly ToggleButton _show = new() { Style = Ui.Style("ToolToggle"), Content = Ui.IconText("Eye", "Önizleme"), ToolTip = "Biçimlendirilmiş görünüm" };
    private readonly TextBox _find = new() { Tag = "Ara (Ctrl+F)", Width = 190, MinHeight = 32, Height = 32, Padding = new Thickness(8, 5, 8, 5) };
    private TextContent? _content;
    private bool _loading;

    public override FileCategory Category => FileCategory.Text;
    public override bool CanSave => true;
    protected override string NewTitle => "Yeni metin";
    protected override string SaveExtension => FilePath is null ? ".txt" : Path.GetExtension(FilePath);
    protected override string SaveFilter => FilePath is null ? "Metin dosyası (*.txt)|*.txt|Markdown (*.md)|*.md" : $"{FileFormats.TypeName(FilePath)} (*{SaveExtension})|*{SaveExtension}|Tüm dosyalar|*.*";

    public TextView()
    {
        var wrap = new ToggleButton { Style = Ui.Style("ToolToggle"), Content = "Satır kaydır", IsChecked = true };
        wrap.Click += (_, _) => _box.TextWrapping = wrap.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _show.Click += (_, _) => TogglePreview();
        var bar = Toolbar(Tool("Undo", "Geri al", () => _box.Undo()), Tool("Redo", "Yinele", () => _box.Redo()), Divider(), _show, wrap, Divider(), _find, Tool("Down", "Sonraki", () => FindNext()), _status);
        DockPanel.SetDock(bar, Dock.Top);
        Content = new DockPanel { Children = { bar, new Grid { Children = { _box, _preview } } } };
        _box.TextChanged += (_, _) => { if (!_loading) { IsModified = true; ShowStatus(); } };
        _find.KeyDown += (_, e) => { if (e.Key == Key.Enter) FindNext(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _find.Focus(); _find.SelectAll(); e.Handled = true; } };
        _show.Visibility = Visibility.Collapsed;
    }

    public static TextView CreateNew() { var v = new TextView(); v.ShowStatus(); return v; }

    public override async Task LoadAsync(string path)
    {
        FilePath = path;
        _content = await Task.Run(() => TextFiles.Read(path));
        _loading = true;
        _box.Text = _content.Text;
        _loading = false;
        ShowStatus();
        if (IsHtml || Is(".md")) _show.Visibility = Visibility.Visible;
        if (Is(".md")) { _show.IsChecked = true; TogglePreview(); }
    }

    private bool Is(string ext) => FilePath is not null && Path.GetExtension(FilePath).Equals(ext, StringComparison.OrdinalIgnoreCase);
    private bool IsHtml => Is(".html") || Is(".htm");

    private void TogglePreview()
    {
        var on = _show.IsChecked == true;
        if (on && !Ui.Try("Önizleme oluşturulamadı", () => _preview.Content = new Border { Padding = new Thickness(24, 16, 12, 0), Child = FlowBridge.Reader(IsHtml ? Importers.FromHtml(_box.Text, Path.GetDirectoryName(FilePath)) : Importers.FromMarkdown(_box.Text, Path.GetDirectoryName(FilePath))) })) return;
        _preview.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _box.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowStatus() => _status.Text = $"{_box.LineCount switch { < 1 => _box.Text.Count(c => c == '\n') + 1, var n => n }:N0} satır · {_box.Text.Length:N0} karakter · {(_content?.Encoding.WebName ?? "utf-8").ToUpperInvariant()}";

    private void FindNext()
    {
        if (_find.Text.Length == 0) return;
        if (_show.IsChecked == true) { _show.IsChecked = false; TogglePreview(); }
        var text = TurkishText.Fold(_box.Text);
        var query = TurkishText.Fold(_find.Text);
        var from = Math.Min(text.Length, _box.SelectionStart + _box.SelectionLength);
        var at = text.IndexOf(query, from, StringComparison.Ordinal);
        if (at < 0) at = text.IndexOf(query, StringComparison.Ordinal);
        if (at < 0) { Ui.Info("Metin bulunamadı."); return; }
        _box.Focus();
        _box.Select(at, query.Length);
        _box.ScrollToLine(Math.Max(0, _box.GetLineIndexFromCharacterIndex(at)));
    }

    protected override Task WriteAsync(string path)
    {
        var (text, like) = (_box.Text, _content);
        return Task.Run(() => TextFiles.Write(path, text, like));
    }

    public override Task<string> GetTextAsync() => IsHtml ? base.GetTextAsync() : Task.FromResult(_box.Text);
}

public sealed class ImageView : DocumentView
{
    private readonly Image _image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Background = Ui.Brush("Bg"), Padding = new Thickness(20) };
    private readonly TextBlock _info = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("Muted"), Margin = new Thickness(12, 0, 0, 0) };

    public override FileCategory Category => FileCategory.Image;

    public ImageView()
    {
        var full = new ToggleButton { Style = Ui.Style("ToolToggle"), Content = Ui.IconText("Search", "Gerçek boyut"), ToolTip = "Sığdır / gerçek boyut" };
        full.Click += (_, _) =>
        {
            var on = full.IsChecked == true;
            _image.Stretch = on ? Stretch.None : Stretch.Uniform;
            _scroll.HorizontalScrollBarVisibility = _scroll.VerticalScrollBarVisibility = on ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        };
        var bar = Toolbar(full, Divider(), Tool("Ocr", "Görseldeki metni tanı", () => Ui.Main.Navigate<Pages.OcrPage>("ocr").Use(FilePath!), "Metni tanı (OCR)"), Tool("Convert", "PDF, PNG ya da JPEG'e dönüştür", () => Ui.Main.Navigate<Pages.ConvertPage>("convert").AcceptFiles([FilePath!]), "Dönüştür"), _info);
        DockPanel.SetDock(bar, Dock.Top);
        _scroll.Content = _image;
        Content = new DockPanel { Children = { bar, _scroll } };
    }

    public override async Task LoadAsync(string path)
    {
        FilePath = path;
        var (pixels, w, h) = await Task.Run(() =>
        {
            using var b = Images.Load(path);
            return (b.GetPixelSpan().ToArray(), b.Width, b.Height);
        });
        var source = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
        source.Freeze();
        _image.Source = source;
        _info.Text = $"{w} × {h} piksel · {FileFormats.SizeText(new FileInfo(path).Length)}";
    }
}

public sealed class ArchiveView : DocumentView
{
    private readonly DataGrid _grid = new() { IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowHeight = 36, Background = Ui.Brush("Bg") };
    private readonly TextBlock _info = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("Muted"), Margin = new Thickness(12, 0, 0, 0) };
    private string? _password;

    public override FileCategory Category => FileCategory.Archive;
    public override bool CanPrint => false;
    public override bool CanExportPdf => false;

    public sealed record Entry(ArchiveItem Item)
    {
        public string Path => Item.Path;
        public string Size => Item.IsFolder ? "" : FileFormats.SizeText(Item.Size);
        public string Type => Item.IsFolder ? "Klasör" : FileFormats.TypeName(Item.Path);
        public string Modified => Item.Modified?.ToString("dd.MM.yyyy HH:mm") ?? "";
    }

    public ArchiveView()
    {
        var bar = Toolbar(Tool("Extract", "Arşivin tamamını çıkar", () => _ = Extract(false), "Tümünü çıkar"), Tool("Download", "Yalnızca seçilenleri çıkar", () => _ = Extract(true), "Seçilenleri çıkar"), _info);
        DockPanel.SetDock(bar, Dock.Top);
        void Col(string header, string path, double width, bool star = false) => _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path), Width = star ? new DataGridLength(1, DataGridLengthUnitType.Star) : width });
        Col("Ad", "Path", 0, true);
        Col("Tür", "Type", 190);
        Col("Boyut", "Size", 100);
        Col("Değiştirilme", "Modified", 150);
        _grid.MouseDoubleClick += (_, _) => _ = Preview();
        Content = new DockPanel { Children = { bar, _grid } };
    }

    public override async Task LoadAsync(string path)
    {
        FilePath = path;
        while (true)
        {
            try
            {
                var items = await Task.Run(() => ArchiveFile.List(path, _password));
                _grid.ItemsSource = items.Select(i => new Entry(i)).ToList();
                _info.Text = $"{items.Count(i => !i.IsFolder):N0} dosya · açılmış boyut {FileFormats.SizeText(items.Sum(i => i.Size))}" + (items.Any(i => i.IsEncrypted) ? " · parolalı" : "");
                return;
            }
            catch (PasswordRequiredException e) { _password = Ask.Password(Path.GetFileName(path), e.WrongPassword) ?? throw new OperationCanceledException(); }
        }
    }

    private async Task Extract(bool selected)
    {
        var only = selected ? _grid.SelectedItems.OfType<Entry>().Select(e => e.Path).ToList() : null;
        if (only is { Count: 0 }) { Ui.Info("Önce listeden dosya seçin."); return; }
        if (Ui.PickFolder("Çıkarılacak klasörü seçin", Path.GetDirectoryName(FilePath)) is not { } folder) return;
        if (!selected) folder = SafePaths.Unique(Path.Combine(folder, Path.GetFileNameWithoutExtension(FilePath!)));
        if (await ExtractTo(folder, only) is { } r)
            Ui.Saved($"{r.Files:N0} dosya çıkarıldı." + (r.Skipped.Count > 0 ? $"\n{r.Skipped.Count} öğe güvenlik nedeniyle atlandı: {string.Join(", ", r.Skipped.Take(3))}" : ""), folder);
    }

    private async Task<ExtractResult?> ExtractTo(string folder, IReadOnlyCollection<string>? only)
    {
        while (true)
        {
            ExtractResult? result = null;
            PasswordRequiredException? locked = null;
            var ok = await Ui.Run("Arşiv çıkarılıyor", (p, ct) =>
            {
                try { result = ArchiveFile.Extract(FilePath!, folder, only, _password, p, ct); }
                catch (PasswordRequiredException e) { locked = e; }
            });
            if (locked is null) return ok ? result : null;
            _password = Ask.Password(Path.GetFileName(FilePath!), locked.WrongPassword);
            if (_password is null) return null;
        }
    }

    /// <summary>Opens a single supported file from a temporary folder.</summary>
    private async Task Preview()
    {
        if (_grid.SelectedItem is not Entry { Item: { IsFolder: false } item }) return;
        if (!FileFormats.IsSupported(item.Path)) { Ui.Info("Bu dosya türü burada açılamıyor; önce çıkarın."); return; }
        var folder = TempFiles.NewDirectory();
        if (await ExtractTo(folder, [item.Path]) is { Files: 1 }) await Ui.Main.OpenFile(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).First());
    }
}

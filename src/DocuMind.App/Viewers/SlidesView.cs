using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using DocuMind.Core.Slides;

namespace DocuMind.App.Viewers;

/// <summary>Slide viewer with text editing, reordering and deletion.</summary>
public sealed class SlidesView : DocumentView
{
    private readonly ListBox _list = new() { Padding = new Thickness(8), Width = 212 };
    private readonly Image _image = new() { Stretch = Stretch.Uniform, Margin = new Thickness(24) };
    private readonly StackPanel _texts = new() { Margin = new Thickness(16) };
    private readonly TextBlock _position = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("Muted"), Margin = new Thickness(8, 0, 8, 0), MinWidth = 60, TextAlignment = TextAlignment.Center };
    private readonly StackPanel _top = new();
    private readonly DispatcherTimer _redraw = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private SlideDeck _deck = null!;
    private string? _modern;
    private int _version;

    public override FileCategory Category => FileCategory.PowerPoint;
    public override bool CanSave => true;
    protected override string SaveFilter => "PowerPoint sunusu (*.pptx)|*.pptx";
    protected override string SaveExtension => ".pptx";
    internal SlideDeck Deck => _deck;
    private int Index => Math.Max(0, _list.SelectedIndex);

    public SlidesView()
    {
        _top.Children.Add(Toolbar(Tool("Left", "Önceki slayt", () => Go(Index - 1)), _position, Tool("Right", "Sonraki slayt", () => Go(Index + 1)), Divider(), Tool("ArrowUp", "Slaytı yukarı taşı", () => Move(-1)), Tool("ArrowDown", "Slaytı aşağı taşı", () => Move(1)),
            Tool("Trash", "Slaytı sil", Delete), Divider(), Tool("Play", "Tam ekran göster (F5)", Present, "Sunuyu göster")));
        DockPanel.SetDock(_top, Dock.Top);
        var left = new Border { Child = _list, Background = Ui.Brush("Side"), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(0, 0, 1, 0) };
        DockPanel.SetDock(left, Dock.Left);
        var right = new Border { Child = new ScrollViewer { Content = _texts, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Width = 300, Background = Ui.Brush("Panel"), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(1, 0, 0, 0) };
        DockPanel.SetDock(right, Dock.Right);
        Content = new DockPanel { Children = { _top, left, right, new Grid { Background = Ui.Brush("Bg"), Children = { _image } } } };
        _list.ItemTemplate = PdfView.ThumbTemplate;
        _list.SelectionChanged += (_, _) => { if (_list.SelectedIndex >= 0) { ShowTexts(); _ = Draw(); } };
        _redraw.Tick += (_, _) => { _redraw.Stop(); _ = Draw(); };
        SizeChanged += (_, _) => { if (_deck is not null) { _redraw.Stop(); _redraw.Start(); } };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F5) { Present(); e.Handled = true; } };
    }

    public override async Task LoadAsync(string path)
    {
        FilePath = path;
        if (LegacyOffice.IsLegacy(path))
        {
            _modern = await Task.Run(() => LegacyOffice.Modernize(path, Hub.Engines));
            _top.Children.Insert(0, Notice("Eski PPT biçimi dönüştürülerek açıldı; metin, konum ve görseller aktarılır, tasarım sadeleşebilir. Düzenlemeler PPTX olarak kaydedilir."));
        }
        _deck = await Task.Run(() => SlideDeck.Open(_modern ?? path));
        Fill(0);
    }

    private void Fill(int select)
    {
        _list.Items.Clear();
        var deck = _deck;
        for (int i = 0, n = deck.SlideCount; i < n; i++)
            _list.Items.Add(new PdfView.ThumbItem(i, deck.Height / deck.Width, k => { var r = deck.Render(k, 260); return (r.Bgra, r.Width, r.Height); }));
        _list.SelectedIndex = Math.Clamp(select, 0, _list.Items.Count - 1);
        _list.ScrollIntoView(_list.SelectedItem);
    }

    private void Go(int i) { if (i >= 0 && i < _list.Items.Count) { _list.SelectedIndex = i; _list.ScrollIntoView(_list.SelectedItem); } }

    private async Task Draw()
    {
        var version = ++_version;
        _position.Text = $"{Index + 1} / {_deck.SlideCount}";
        var width = (int)Math.Clamp((_image.ActualWidth > 50 ? _image.ActualWidth : 900) * VisualTreeHelper.GetDpi(this).DpiScaleX, 400, 3200);
        int index = Index;
        try
        {
            var r = await Task.Run(() => _deck.Render(index, width));
            if (version == _version) _image.Source = Ui.Bitmap(r.Bgra, r.Width, r.Height);
        }
        catch (ObjectDisposedException) { }
        catch (Exception e) { Ui.Error(e, "Slayt çizilemedi"); }
    }

    private void ShowTexts()
    {
        _texts.Children.Clear();
        _texts.Children.Add(new TextBlock { Text = "Slayt metinleri", Style = Ui.Style("H2"), Margin = new Thickness(0, 0, 0, 12) });
        var index = Index;
        var items = _deck.GetTexts(index);
        if (items.Count == 0) _texts.Children.Add(new TextBlock { Text = "Bu slaytta düzenlenebilir metin yok.", Style = Ui.Style("Body") });
        foreach (var t in items)
        {
            var box = new TextBox { Text = t.Text.Replace('\v', '\n'), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 14) };
            var hadBreaks = t.Text.Contains('\v');
            if (hadBreaks) box.IsReadOnly = true; // manual breaks inside a paragraph cannot be told apart from new paragraphs here
            box.ToolTip = hadBreaks ? "Bu kutuda satır içi kesmeler var; biçimi bozmamak için PowerPoint'te düzenleyin." : null;
            box.TextChanged += (_, _) =>
            {
                if (!Ui.Try("Metin değiştirilemedi", () => _deck.SetText(index, t.ShapeId, box.Text))) return;
                IsModified = true;
                _redraw.Stop();
                _redraw.Start();
            };
            _texts.Children.Add(new TextBlock { Text = t.Name, Style = Ui.Style("Label") });
            _texts.Children.Add(box);
        }
        if (_deck.GetNotes(index) is { Length: > 0 } notes)
        {
            _texts.Children.Add(new TextBlock { Text = "Konuşmacı notu", Style = Ui.Style("Label"), Margin = new Thickness(0, 6, 0, 6) });
            _texts.Children.Add(new TextBlock { Text = notes, Style = Ui.Style("Body") });
        }
    }

    private void Move(int step)
    {
        int from = Index, to = from + step;
        if (to < 0 || to >= _deck.SlideCount) return;
        if (!Ui.Try("Slayt taşınamadı", () => _deck.Move(from, to))) return;
        IsModified = true;
        Fill(to);
    }

    private void Delete()
    {
        var i = Index;
        if (!Ask.Confirm("Slayt silinsin mi?", $"{i + 1}. slayt bu sunudan silinecek. Dosyayı kaydedene kadar özgün sunu değişmez.", "Sil", true)) return;
        if (!Ui.Try("Slayt silinemedi", () => _deck.Delete(i))) return;
        IsModified = true;
        Fill(i);
    }

    private void Present()
    {
        var image = new Image { Stretch = Stretch.Uniform };
        var w = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, WindowState = WindowState.Maximized, Background = Brushes.Black, Content = image, Owner = Ui.Main, Cursor = Cursors.None, Title = Title };
        var at = Index;
        async Task Show()
        {
            try
            {
                var width = (int)Math.Clamp(w.ActualWidth * VisualTreeHelper.GetDpi(w).DpiScaleX, 800, 3840);
                var i = at;
                var r = await Task.Run(() => _deck.Render(i, width));
                if (i == at) image.Source = Ui.Bitmap(r.Bgra, r.Width, r.Height);
            }
            catch (Exception e) { Log.Error("Sunum çizilemedi", e); }
        }
        void Step(int d) { var n = at + d; if (n >= 0 && n < _deck.SlideCount) { at = n; _ = Show(); } else if (n >= _deck.SlideCount) w.Close(); }
        w.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) w.Close();
            else if (e.Key is Key.Right or Key.Down or Key.Space or Key.PageDown or Key.Enter) Step(1);
            else if (e.Key is Key.Left or Key.Up or Key.PageUp or Key.Back) Step(-1);
        };
        w.MouseLeftButtonDown += (_, _) => Step(1);
        w.Loaded += (_, _) => _ = Show();
        w.ShowDialog();
        Go(at);
    }

    protected override Task WriteAsync(string path) => Task.Run(() => _deck.Save(path));

    public override void Close()
    {
        _redraw.Stop();
        _deck?.Dispose();
        TempFiles.DeleteWorkingCopy(_modern);
    }
}

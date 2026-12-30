using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.Core.Common;
using DocuMind.Core.Pdf;

namespace DocuMind.App.Viewers;

/// <summary>PDF reader with search, selection, annotations, stamps and undo. Edits go to private working copies.</summary>
public sealed class PdfView : DocumentView
{
    private readonly PdfCanvas _canvas = new();
    private readonly TextBox _pageBox = new() { Width = 46, MinHeight = 32, Height = 32, Padding = new Thickness(4, 5, 4, 5), HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _pageCount = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("Muted"), Margin = new Thickness(6, 0, 6, 0) };
    private readonly Button _zoomText = new() { Style = Ui.Style("Ghost"), Width = 62, Padding = new Thickness(0), Height = 34, ToolTip = "Yakınlaştırma seçenekleri" };
    private readonly TextBox _find = new() { Tag = "Belgede ara (Ctrl+F)", Width = 190, MinHeight = 32, Height = 32, Padding = new Thickness(8, 5, 8, 5) };
    private readonly TextBlock _findInfo = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("Muted"), Margin = new Thickness(8, 0, 4, 0), MinWidth = 44 };
    private readonly ListBox _thumbs = new() { Padding = new Thickness(8) };
    private readonly StackPanel _notes = new() { Margin = new Thickness(10) };
    private readonly Border _side = new() { Width = 196, Background = Ui.Brush("Side"), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(0, 0, 1, 0) };
    private readonly Button _undo;
    private readonly Dictionary<PdfTool, RadioButton> _tools = [];
    private readonly StackPanel _top = new();

    private readonly Stack<string> _history = new();
    private string _work = "";
    private string? _password;
    private PdfFile? _pdf;
    private byte[]? _signature;
    private List<PdfSearchHit> _hits = [];
    private int _hit = -1;
    private CancellationTokenSource _search = new();
    private bool _fitWidth = true, _syncing;

    public override FileCategory Category => FileCategory.Pdf;
    public override bool CanSave => true;
    protected override string SaveFilter => Ui.PdfFilter;
    protected override string SaveExtension => ".pdf";
    public PdfSource Source => new(_work, _password);
    internal PdfCanvas Canvas => _canvas;

    public PdfView()
    {
        _undo = Tool("Undo", "Son değişikliği geri al (Ctrl+Z)", Undo);
        _undo.IsEnabled = false;
        RadioButton T(PdfTool t, string icon, string text, string tip)
        {
            var b = new RadioButton { Style = Ui.Style("ToolRadio"), Content = Ui.IconText(icon, text), ToolTip = tip, IsChecked = t == PdfTool.Select, GroupName = "t" + GetHashCode() };
            b.Checked += (_, _) => UseTool(t);
            return _tools[t] = b;
        }
        var side = new System.Windows.Controls.Primitives.ToggleButton { Style = Ui.Style("ToolToggle"), Content = new Icon { Kind = "Sidebar", Size = 17 }, ToolTip = "Yan paneli göster / gizle", IsChecked = true };
        side.Click += (_, _) => _side.Visibility = side.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        _top.Children.Add(Toolbar(side, Divider(), Tool("Up", "Önceki sayfa", () => _canvas.GoToPage(_canvas.CurrentPage - 1)), _pageBox, _pageCount, Tool("Down", "Sonraki sayfa", () => _canvas.GoToPage(_canvas.CurrentPage + 1)), Divider(),
            Tool("Minus", "Uzaklaştır (Ctrl+-)", () => SetZoom(_canvas.Zoom / 1.15)), _zoomText, Tool("Plus", "Yakınlaştır (Ctrl++)", () => SetZoom(_canvas.Zoom * 1.15)), Tool("FitWidth", "Genişliğe sığdır", FitWidth), Divider(),
            _find, _findInfo, Tool("Up", "Önceki sonuç (Shift+Enter)", () => MoveHit(-1)), Tool("Down", "Sonraki sonuç (Enter)", () => MoveHit(1))));
        _top.Children.Add(Toolbar(T(PdfTool.Select, "Select", "Seç", "Metin seç ve kopyala"), T(PdfTool.Highlight, "Highlight", "Vurgula", "Metnin üzerinden geçerek vurgulayın"), T(PdfTool.Comment, "Comment", "Yorum", "Metin seçip yorum ekleyin"),
            T(PdfTool.Note, "Note", "Not", "Tıkladığınız yere not iğnesi ekler"), T(PdfTool.Text, "Text", "Metin", "Tıkladığınız yere metin yazar"), T(PdfTool.Signature, "Pen", "İmza", "Çizdiğiniz imzayı sayfaya yerleştirir"),
            Divider(), _undo, Divider(), Tool("Watermark", "Bu belgeye filigran ekle", Watermark, "Filigran"), Tool("Pages", "Sayfaları sil, döndür, sırala", Organize, "Sayfaları düzenle")));
        DockPanel.SetDock(_top, Dock.Top);

        var tabs = new Grid { Margin = new Thickness(8, 8, 8, 0), ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
        var scrollThumbs = _thumbs;
        var scrollNotes = new ScrollViewer { Content = _notes, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
        var a = new RadioButton { Style = Ui.Style("Segment"), Content = "Sayfalar", IsChecked = true, Padding = new Thickness(4, 0, 4, 0) };
        var b = new RadioButton { Style = Ui.Style("Segment"), Content = "Notlar", Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(0, 0, 0, 6) };
        a.Checked += (_, _) => { scrollThumbs.Visibility = Visibility.Visible; scrollNotes.Visibility = Visibility.Collapsed; };
        b.Checked += (_, _) => { scrollThumbs.Visibility = Visibility.Collapsed; scrollNotes.Visibility = Visibility.Visible; };
        Grid.SetColumn(b, 1);
        tabs.Children.Add(a);
        tabs.Children.Add(b);
        DockPanel.SetDock(tabs, Dock.Top);
        _side.Child = new DockPanel { Children = { tabs, new Grid { Children = { scrollThumbs, scrollNotes } } } };
        DockPanel.SetDock(_side, Dock.Left);

        var scroll = new ScrollViewer { Content = _canvas, CanContentScroll = true, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Visible, Focusable = false };
        Content = new DockPanel { Children = { _top, _side, scroll } };

        _canvas.ViewChanged += OnViewChanged;
        _canvas.ViewportResized += () => { if (_fitWidth) _canvas.Zoom = _canvas.FitZoom(false); };
        _canvas.SelectionFinished += OnSelection;
        _canvas.PointPicked += OnPoint;
        _canvas.CopyRequested += Copy;
        _canvas.ContextMenu = new ContextMenu();
        _canvas.ContextMenuOpening += (_, _) =>
        {
            var m = _canvas.ContextMenu.Items;
            m.Clear();
            m.Add(Ui.Item("Copy", "Kopyala", Copy, _canvas.HasSelection));
            m.Add(Ui.Item("Highlight", "Vurgula", () => _ = Highlight(null), _canvas.HasSelection));
            m.Add(Ui.Item("Comment", "Yorum ekle", CommentSelection, _canvas.HasSelection));
            m.Add(new Separator());
            m.Add(Ui.Item("Select", "Tümünü seç", _canvas.SelectAll));
        };
        _pageBox.KeyDown += (_, e) => { if (e.Key == Key.Enter && int.TryParse(_pageBox.Text, out var n)) { _canvas.GoToPage(Math.Clamp(n, 1, _pdf!.PageCount) - 1); _canvas.Focus(); } };
        _find.TextChanged += async (_, _) => await Find();
        _find.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) MoveHit(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
            else if (e.Key == Key.Escape) { _find.Clear(); _canvas.Focus(); }
        };
        _thumbs.SelectionChanged += (_, _) => { if (!_syncing && _thumbs.SelectedIndex >= 0) _canvas.GoToPage(_thumbs.SelectedIndex); };
        _zoomText.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = _zoomText, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            menu.Items.Add(Ui.Item("FitWidth", "Genişliğe sığdır", FitWidth));
            menu.Items.Add(Ui.Item("Maximize", "Tüm sayfa", () => SetZoom(_canvas.FitZoom(true))));
            menu.Items.Add(new Separator());
            foreach (var z in new[] { 50, 75, 100, 125, 150, 200, 300 }) menu.Items.Add(Ui.Item("", $"%{z}", () => SetZoom(z / 100.0)));
            menu.IsOpen = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.F) { _find.Focus(); _find.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Z && e.OriginalSource is not TextBox) { Undo(); e.Handled = true; }
        };
        Loaded += (_, _) => _canvas.Focus();
    }

    // ---- loading --------------------------------------------------------------------------------------------------

    public override async Task LoadAsync(string path)
    {
        FilePath = path;
        var wrong = false;
        while (_pdf is null)
        {
            try { _pdf = await Task.Run(() => PdfFile.Open(path, _password)); }
            catch (PasswordRequiredException e)
            {
                wrong = e.WrongPassword;
                _password = Ask.Password(Path.GetFileName(path), wrong) ?? throw new OperationCanceledException();
            }
        }
        _work = path;
        if (_pdf.IsRestricted) _top.Children.Insert(0, Notice("Belgenin sahibi bazı işlemleri kısıtlamış. Kısıtlı işlemler için belgeyi izin parolasıyla açın.", "Lock"));
        ShowDocument();
        var saved = Hub.Store.PdfZoom;
        if (saved > 0) { _fitWidth = false; _canvas.Zoom = saved; }
    }

    private void ShowDocument()
    {
        _canvas.SetDocument(_pdf!);
        _pageCount.Text = $"/ {_pdf!.PageCount}";
        var pdf = _pdf;
        _syncing = true;
        _thumbs.Items.Clear();
        for (var i = 0; i < pdf.PageCount; i++)
        {
            var n = i;
            var size = pdf.PageCount > 400 ? new PageSize(595, 842) : pdf.GetPageSize(i);
            // Items are plain containers; the preview inside is created by the virtualizing panel when it becomes visible.
            _thumbs.Items.Add(new ThumbItem(n, size.Height / size.Width, p =>
            {
                var s = pdf.GetPageSize(p);
                var r = pdf.Render(p, 220 / s.Width);
                return (r.Bgra, r.Width, r.Height);
            }));
        }
        _thumbs.ItemTemplate = ThumbTemplate;
        _syncing = false;
        OnViewChanged();
        ShowNotes();
    }

    public sealed record ThumbItem(int Index, double Aspect, Func<int, (byte[], int, int)> Render)
    {
        public string Label => (Index + 1).ToString();
        public PageThumb Thumb => new(Index, 128, Math.Clamp(Aspect, 0.3, 3), Render);
    }

    internal static readonly DataTemplate ThumbTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(
        """
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
          <StackPanel HorizontalAlignment="Center"><ContentControl Content="{Binding Thumb, Mode=OneTime}" Focusable="False"/><TextBlock Text="{Binding Label, Mode=OneTime}" HorizontalAlignment="Center" Margin="0,5,0,0" FontSize="12"/></StackPanel>
        </DataTemplate>
        """);

    private void OnViewChanged()
    {
        if (_pdf is null) return;
        var page = _canvas.CurrentPage;
        if (!_pageBox.IsKeyboardFocused) _pageBox.Text = (page + 1).ToString();
        _zoomText.Content = $"%{_canvas.Zoom * 100:0}";
        if (_thumbs.SelectedIndex == page) return;
        _syncing = true;
        _thumbs.SelectedIndex = page;
        if (_thumbs.IsVisible) _thumbs.ScrollIntoView(_thumbs.SelectedItem);
        _syncing = false;
    }

    private void SetZoom(double z)
    {
        _fitWidth = false;
        _canvas.Zoom = z;
        Hub.Store.PdfZoom = _canvas.Zoom;
    }

    private void FitWidth()
    {
        _fitWidth = true;
        _canvas.Zoom = _canvas.FitZoom(false);
        Hub.Store.PdfZoom = 0;
    }

    // ---- search ---------------------------------------------------------------------------------------------------

    internal async Task Find(string? text = null)
    {
        if (text is not null && _find.Text != text) { _find.Text = text; return; }
        _search.Cancel();
        _search = new CancellationTokenSource();
        var ct = _search.Token;
        var query = _find.Text;
        _hits = [];
        _hit = -1;
        if (query.Trim().Length < 2)
        {
            _findInfo.Text = "";
            _canvas.ShowHits([], -1);
            return;
        }
        try
        {
            await Task.Delay(250, ct); // wait until typing stops
            _findInfo.Text = "…";
            var pdf = _pdf!;
            var hits = await Task.Run(() => pdf.Search(query, ct).Take(5000).ToList(), ct);
            if (ct.IsCancellationRequested) return;
            _hits = hits;
            _hit = hits.Count == 0 ? -1 : Math.Max(0, hits.FindIndex(h => h.Page >= _canvas.CurrentPage));
            ShowHit();
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e) { Ui.Error(e, "PDF araması"); }
    }

    private void MoveHit(int step)
    {
        if (_hits.Count == 0) return;
        _hit = (_hit + step + _hits.Count) % _hits.Count;
        ShowHit();
    }

    private void ShowHit()
    {
        _findInfo.Text = _hits.Count == 0 ? "Sonuç yok" : $"{_hit + 1} / {_hits.Count}";
        _canvas.ShowHits(_hits, _hit);
    }

    // ---- tools ----------------------------------------------------------------------------------------------------

    private void UseTool(PdfTool tool)
    {
        if (tool == PdfTool.Signature)
        {
            _signature = Ask.Signature();
            if (_signature is null) { _tools[PdfTool.Select].IsChecked = true; return; }
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(_signature);
            image.EndInit();
            _canvas.Ghost = image;
            var w = 150.0;
            _canvas.GhostSize = new Size(w, w * image.PixelHeight / image.PixelWidth);
            Ui.Info("İmzayı yerleştirmek için sayfada bir noktaya tıklayın.");
        }
        _canvas.Tool = tool;
        if (_canvas.HasSelection) OnSelection();
    }

    private void OnSelection()
    {
        if (_canvas.Tool == PdfTool.Highlight) _ = Highlight(null);
        else if (_canvas.Tool == PdfTool.Comment) CommentSelection();
    }

    private void Copy()
    {
        if (!_canvas.HasSelection) return;
        if (!_pdf!.Rights.HasFlag(PdfRights.Copy)) { Ui.Error("Belgenin sahibi metin kopyalamayı kısıtlamış."); return; }
        Ui.CopyText(_canvas.SelectedText);
    }

    private void CommentSelection()
    {
        var text = Ask.Text("Yorum ekle", "Seçili metin için yorumunuz", ok: "Ekle", multiline: true, validate: t => string.IsNullOrWhiteSpace(t) ? "Yorum boş olamaz." : null);
        if (text is not null) _ = Highlight(text);
    }

    internal async Task Highlight(string? comment)
    {
        var lines = _canvas.SelectedLines();
        _canvas.ClearSelection();
        if (lines.Count == 0) return;
        await Apply("Açıklama ekleniyor", (src, dst) =>
        {
            var current = src;
            for (var i = 0; i < lines.Count; i++)
            {
                var next = i == lines.Count - 1 ? dst : TempFiles.NewFile(".pdf");
                PdfTools.AddHighlight(current, lines[i].Page, lines[i].Lines, i == 0 ? comment : null, comment is null ? "#F4CE4B" : "#8EC5FF", Environment.UserName, next);
                if (current != src) TempFiles.DeleteWorkingCopy(current.Path);
                current = new PdfSource(next, _password);
            }
        });
    }

    private async void OnPoint(int page, double x, double y)
    {
        switch (_canvas.Tool)
        {
            case PdfTool.Note:
                if (Ask.Text("Not ekle", $"{page + 1}. sayfaya eklenecek not", ok: "Ekle", multiline: true, validate: t => string.IsNullOrWhiteSpace(t) ? "Not boş olamaz." : null) is { } note)
                    await Apply("Not ekleniyor", (s, d) => PdfTools.AddNote(s, page, x, y, note, Environment.UserName, d));
                break;
            case PdfTool.Text:
                if (Ask.Text("Metin yaz", "Sayfaya yazılacak metin", ok: "Yaz", multiline: true, validate: t => string.IsNullOrWhiteSpace(t) ? "Metin boş olamaz." : null) is { } text)
                    await Apply("Metin ekleniyor", (s, d) => PdfTools.PlaceText(s, page, text, x, y - 8, 12, "#111827", d));
                break;
            case PdfTool.Signature when _signature is { } png:
                var size = _canvas.GhostSize;
                await Apply("İmza yerleştiriliyor", (s, d) => PdfTools.PlaceImage(s, page, png, new ViewRect(x, y, size.Width, size.Height), d));
                _tools[PdfTool.Select].IsChecked = true;
                break;
        }
    }

    private async void Watermark()
    {
        if (Pages.PdfForms.AskWatermark() is { } o) await Apply("Filigran ekleniyor", (s, d) => PdfTools.Watermark(s, o, d));
    }

    private async void Organize()
    {
        var plan = Pages.PageOrganizer.Show(_pdf!);
        if (plan is not null) await Apply("Sayfalar düzenleniyor", (s, d) => PdfTools.Reorganize(s, plan, d));
    }

    /// <summary>Runs an edit from the current working copy into a new one and shows the result. The original stays as it is.</summary>
    internal async Task<bool> Apply(string title, Action<PdfSource, string> edit)
    {
        var next = TempFiles.NewFile(".pdf");
        PdfFile? opened = null;
        var source = Source;
        if (!await Ui.Run(title, (_, _) => { edit(source, next); opened = PdfFile.Open(next, _password); }))
        {
            TempFiles.DeleteWorkingCopy(next);
            return false;
        }
        _history.Push(_work);
        Replace(next, opened!);
        IsModified = true;
        return true;
    }

    private void Undo()
    {
        if (_history.Count == 0) return;
        var previous = _history.Pop();
        Ui.Try("Geri alınamadı", () =>
        {
            var pdf = PdfFile.Open(previous, _password);
            var old = _work;
            Replace(previous, pdf);
            TempFiles.DeleteWorkingCopy(old);
            IsModified = _history.Count > 0;
        });
    }

    private void Replace(string path, PdfFile pdf)
    {
        double y = _canvas.VerticalOffset, x = _canvas.HorizontalOffset;
        var old = _pdf;
        _work = path;
        _pdf = pdf;
        ShowDocument();
        old?.Dispose();
        _canvas.SetVerticalOffset(y);
        _canvas.SetHorizontalOffset(x);
        _undo.IsEnabled = _history.Count > 0;
        if (_find.Text.Trim().Length > 1) _ = Find();
    }

    // ---- annotation list ------------------------------------------------------------------------------------------

    private async void ShowNotes()
    {
        var pdf = _pdf!;
        List<PdfAnnotationInfo> list;
        try { list = await Task.Run(pdf.GetAnnotations); }
        catch (Exception e) when (e is ObjectDisposedException or DocuMindException) { return; }
        if (pdf != _pdf) return;
        _notes.Children.Clear();
        if (list.Count == 0)
        {
            _notes.Children.Add(new TextBlock { Text = "Bu belgede vurgu, yorum ya da not yok.", Style = Ui.Style("Small"), Margin = new Thickness(4, 8, 4, 0) });
            return;
        }
        foreach (var a in list)
        {
            var remove = new Button { Style = Ui.Style("IconBtn"), Width = 24, Height = 24, Content = new Icon { Kind = "Trash", Size = 13 }, ToolTip = "Sil", VerticalAlignment = VerticalAlignment.Top };
            remove.Click += async (_, e) => { e.Handled = true; await Apply("Açıklama siliniyor", (s, d) => PdfTools.RemoveAnnotation(s, a.Page, a.Index, d)); };
            DockPanel.SetDock(remove, Dock.Right);
            var kind = a.Kind == PdfAnnotationKind.Note ? "Not" : a.Text.Length > 0 ? "Yorum" : "Vurgu";
            var card = new Border
            {
                Background = Ui.Brush("Panel"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 6, 8), Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand,
                Child = new DockPanel { Children = { remove, new StackPanel { Children = { new TextBlock { Text = $"{kind} · {a.Page + 1}. sayfa", FontSize = 11.5, Foreground = Ui.Brush("Accent") }, new TextBlock { Text = a.Text.Length > 0 ? a.Text : "Vurgulanan metin", TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 3, 0, 0) } } } } }
            };
            card.MouseLeftButtonUp += (_, _) => _canvas.GoToPage(a.Page, Math.Max(1, a.Bounds.Y));
            _notes.Children.Add(card);
        }
    }

    // ---- output ---------------------------------------------------------------------------------------------------

    protected override Task WriteAsync(string path)
    {
        var work = _work;
        if (FilePath is not null && SafePaths.Same(path, FilePath) && _history.Contains(FilePath))
        {
            // "Undo" must still be able to go back to the content that is about to be replaced.
            var backup = TempFiles.NewFile(".pdf");
            File.Copy(FilePath, backup);
            var steps = _history.Reverse().Select(h => h == FilePath ? backup : h).ToList();
            _history.Clear();
            foreach (var s in steps) _history.Push(s);
        }
        return Task.Run(() => SafePaths.WriteAtomically(path, t => File.Copy(work, t, true)));
    }

    public override Task<PdfSource> ToPdfAsync(CancellationToken ct) => Task.FromResult(Source);
    public override void Print() => _ = Printing.PrintAsync(Source, Title);
    public override Task<string> GetTextAsync()
    {
        var s = Source;
        return Task.Run(() => Core.Conversion.DocumentText.Extract(s.Path, s.Password));
    }

    public override void Close()
    {
        _search.Cancel();
        _pdf?.Dispose();
        foreach (var f in _history.Append(_work)) TempFiles.DeleteWorkingCopy(f);
    }
}

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using Block = System.Windows.Documents.Block;
using Fonts = System.Windows.Media.Fonts;
using Inline = System.Windows.Documents.Inline;

namespace DocuMind.App.Viewers;

/// <summary>Word editor. Saving rewrites only the paragraphs that changed.</summary>
public sealed class WordView : DocumentView
{
    private readonly RichTextBox _box;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly StackPanel _top = new();
    private readonly ComboBox _style = new() { Width = 130, Height = 32, Margin = new Thickness(0, 1, 4, 1), ToolTip = "Paragraf stili" };
    private readonly ComboBox _font = new() { Width = 160, Height = 32, Margin = new Thickness(0, 1, 4, 1), ToolTip = "Yazı tipi" };
    private readonly ComboBox _size = new() { Width = 72, Height = 32, Margin = new Thickness(0, 1, 4, 1), ToolTip = "Punto" };
    private readonly Dictionary<string, ToggleButton> _toggles = [];
    private readonly TextBlock _status = new() { Foreground = Ui.Brush("Muted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private string _source = "";
    private bool _ownsSource, _updating, _loading;
    private PageSetup _page = new();

    private static readonly double[] HeadingSize = [11, 20, 16, 13, 11.5];

    public override FileCategory Category => FileCategory.Word;
    public override bool CanSave => true;
    protected override string SaveFilter => "Word belgesi (*.docx)|*.docx";
    protected override string SaveExtension => ".docx";
    internal RichTextBox Editor => _box;

    public WordView()
    {
        _box = new RichTextBox
        {
            Background = Brushes.White, Foreground = Brushes.Black, CaretBrush = Brushes.Black, BorderThickness = new Thickness(0), Padding = new Thickness(0), AcceptsTab = true, IsDocumentEnabled = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24),
            SelectionBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), LayoutTransform = _scale, UndoLimit = 200
        };
        _box.TextChanged += (_, _) => { if (!_loading) { IsModified = true; CountWords(); } };
        _box.SelectionChanged += (_, _) => ShowFormat();

        ToggleButton G(string key, string icon, string tip, ICommand command)
        {
            var b = new ToggleButton { Style = Ui.Style("ToolToggle"), Content = new Icon { Kind = icon, Size = 16 }, ToolTip = tip, Command = command, CommandTarget = _box, Focusable = false };
            return _toggles[key] = b;
        }
        foreach (var s in new[] { "Normal", "Başlık 1", "Başlık 2", "Başlık 3", "Başlık 4" }) _style.Items.Add(s);
        foreach (var f in Fonts.SystemFontFamilies.Select(f => f.Source).Order()) _font.Items.Add(f);
        foreach (var s in new[] { 8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 32, 40, 48, 60, 72 }) _size.Items.Add(s.ToString());
        _style.SelectionChanged += (_, _) => { if (!_updating && _style.SelectedIndex >= 0) ApplyStyle(_style.SelectedIndex); };
        _font.SelectionChanged += (_, _) => { if (!_updating && _font.SelectedItem is string f) Apply(TextElement.FontFamilyProperty, FlowBridge.Family(f)); };
        _size.SelectionChanged += (_, _) => { if (!_updating && _size.SelectedItem is string s) Apply(TextElement.FontSizeProperty, double.Parse(s) * 96 / 72); };

        Button color = null!, mark = null!;
        color = Tool("Text", "Yazı rengi", () => Palette(color, TextElement.ForegroundProperty, ["#000000", "#C0392B", "#D97706", "#15803D", "#1D4ED8", "#7E22CE", "#6B7280"]));
        mark = Tool("Highlight", "Vurgu rengi", () => Palette(mark, TextElement.BackgroundProperty, ["", "#FFF59D", "#BBF7D0", "#BFDBFE", "#FBCFE8", "#FED7AA"]));
        _top.Children.Add(Toolbar(
            Tool("Undo", "Geri al (Ctrl+Z)", () => _box.Undo()), Tool("Redo", "Yinele (Ctrl+Y)", () => _box.Redo()), Divider(), _style, _font, _size, Divider(),
            G("b", "Bold", "Kalın (Ctrl+B)", EditingCommands.ToggleBold), G("i", "Italic", "İtalik (Ctrl+I)", EditingCommands.ToggleItalic), G("u", "Underline", "Altı çizili (Ctrl+U)", EditingCommands.ToggleUnderline), color, mark, Divider(),
            G("l", "AlignLeft", "Sola hizala", EditingCommands.AlignLeft), G("c", "AlignCenter", "Ortala", EditingCommands.AlignCenter), G("r", "AlignRight", "Sağa hizala", EditingCommands.AlignRight), G("j", "AlignJustify", "İki yana yasla", EditingCommands.AlignJustify), Divider(),
            G("ul", "Bullets", "Madde işaretleri", EditingCommands.ToggleBullets), G("ol", "Numbers", "Numaralı liste", EditingCommands.ToggleNumbering), Divider(), Tool("Image2", "Görsel ekle", InsertImage)));
        DockPanel.SetDock(_top, Dock.Top);

        var zoom = new Slider { Minimum = 0.5, Maximum = 2, Value = 1, Width = 130, SmallChange = 0.1, LargeChange = 0.25, ToolTip = "Yakınlaştırma" };
        var percent = new TextBlock { Text = "%100", Width = 44, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("Muted"), FontSize = 12 };
        zoom.ValueChanged += (_, e) => { _scale.ScaleX = _scale.ScaleY = e.NewValue; percent.Text = $"%{e.NewValue * 100:0}"; };
        var bar = new DockPanel { LastChildFill = false, Height = 32 };
        DockPanel.SetDock(percent, Dock.Right);
        DockPanel.SetDock(zoom, Dock.Right);
        bar.Children.Add(_status);
        bar.Children.Add(percent);
        bar.Children.Add(zoom);
        var bottom = new Border { Child = bar, Background = Ui.Brush("Panel"), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(14, 0, 14, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);

        var scroll = new ScrollViewer { Content = _box, Background = Ui.Brush("Bg"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        // The editor itself does not scroll, so the wheel has to reach the outer viewer.
        _box.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control) zoom.Value += e.Delta > 0 ? 0.1 : -0.1;
            else scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta);
            e.Handled = true;
        };
        Content = new DockPanel { Children = { _top, bottom, scroll } };
    }

    public static WordView CreateNew()
    {
        var v = new WordView { _source = TempFiles.NewFile(".docx"), _ownsSource = true };
        DocxWriter.CreateNew(new RichDocument { Blocks = { ParagraphBlock.Of("") } }, v._source);
        v.Show(DocxReader.Read(v._source));
        return v;
    }

    public override async Task LoadAsync(string path)
    {
        FilePath = path;
        _source = path;
        if (LegacyOffice.IsLegacy(path))
        {
            _source = await Task.Run(() => LegacyOffice.Modernize(path, Hub.Engines));
            _ownsSource = true;
            _top.Children.Insert(0, Notice("Eski DOC biçimi dönüştürülerek açıldı. Özgün dosya değişmez; düzenlemeler DOCX olarak kaydedilir."));
        }
        var source = _source;
        var doc = await Task.Run(() => DocxReader.Read(source));
        if (doc.Limitations.Count > 0) _top.Children.Insert(0, Notice(string.Join(" ", doc.Limitations)));
        Show(doc);
    }

    private void Show(RichDocument doc)
    {
        _loading = true;
        _page = doc.Page;
        _box.Width = doc.Page.Width * 96 / 72;
        _box.MinHeight = doc.Page.Height * 96 / 72;
        _box.Document = FlowBridge.Build(doc);
        // A RichTextBox ignores the document's own page margins.
        _box.Padding = new Thickness(Math.Max(0, doc.Page.Left * 96 / 72 - 5), doc.Page.Top * 96 / 72, Math.Max(0, doc.Page.Right * 96 / 72 - 7), doc.Page.Bottom * 96 / 72);
        _box.IsUndoEnabled = false; // the load itself must not be undoable
        _box.IsUndoEnabled = true;
        _loading = false;
        CountWords();
        ShowFormat();
    }

    private void CountWords()
    {
        var words = 0;
        var inside = false;
        foreach (var c in new TextRange(_box.Document.ContentStart, _box.Document.ContentEnd).Text)
        {
            var letter = char.IsLetterOrDigit(c);
            if (letter && !inside) words++;
            inside = letter || inside && c is '\'' or '’' or '-';
        }
        _status.Text = $"{words:N0} sözcük";
    }

    // ---- formatting -----------------------------------------------------------------------------------------------

    private void Apply(DependencyProperty property, object? value)
    {
        _box.Selection.ApplyPropertyValue(property, value);
        _box.Focus();
    }

    private void ApplyStyle(int level)
    {
        _box.BeginChange();
        try
        {
            for (var p = _box.Selection.Start.Paragraph; p is not null; p = NextParagraph(p))
            {
                FlowBridge.SetHeading(p, level);
                var range = new TextRange(p.ContentStart, p.ContentEnd);
                range.ApplyPropertyValue(TextElement.FontSizeProperty, HeadingSize[level] * 96 / 72);
                range.ApplyPropertyValue(TextElement.FontWeightProperty, level > 0 ? FontWeights.Bold : FontWeights.Normal);
                if (_box.Selection.End.CompareTo(p.ContentEnd) <= 0) break;
            }
        }
        finally { _box.EndChange(); }
        IsModified = true;
        _box.Focus();
    }

    private static Paragraph? NextParagraph(Paragraph p)
    {
        for (var at = p.ElementEnd.GetNextContextPosition(LogicalDirection.Forward); at is not null; at = at.GetNextContextPosition(LogicalDirection.Forward))
            if (at.Paragraph is { } n && n != p) return n;
        return null;
    }

    private void Palette(Button anchor, DependencyProperty property, string[] colors)
    {
        var panel = new WrapPanel { Width = 150, Margin = new Thickness(6) };
        var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        foreach (var c in colors)
        {
            var b = new Button
            {
                Width = 30, Height = 30, Padding = new Thickness(0), Margin = new Thickness(3), ToolTip = c.Length == 0 ? "Vurguyu kaldır" : c,
                Background = c.Length == 0 ? Brushes.Transparent : (Brush)new BrushConverter().ConvertFromString(c)!, Content = c.Length == 0 ? new Icon { Kind = "Close", Size = 14 } : null
            };
            b.Click += (_, _) => { popup.IsOpen = false; Apply(property, c.Length == 0 ? null : b.Background); };
            panel.Children.Add(b);
        }
        popup.Child = new Border { Child = panel, Background = Ui.Brush("Raised"), BorderBrush = Ui.Brush("LineStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10) };
        popup.IsOpen = true;
    }

    private void InsertImage()
    {
        if (Ui.PickFiles("Görsel ekle", Ui.ImageFilter, false) is not [var path]) return;
        Ui.Try("Görsel eklenemedi", () =>
        {
            using var bmp = Images.Load(path); // also applies the camera orientation and understands WebP
            using var image = SkiaSharp.SKImage.FromBitmap(bmp);
            using var data = image.Encode(Path.GetExtension(path).StartsWith(".jp", StringComparison.OrdinalIgnoreCase) ? SkiaSharp.SKEncodedImageFormat.Jpeg : SkiaSharp.SKEncodedImageFormat.Png, 90);
            var c = FlowBridge.NewImage(data.ToArray(), _page.ContentWidth * 96 / 72);
            _box.BeginChange();
            _box.Selection.Text = "";
            var at = _box.CaretPosition.GetInsertionPosition(LogicalDirection.Forward);
            if (at.Parent is Run run && at.GetTextRunLength(LogicalDirection.Forward) > 0 && at.GetTextRunLength(LogicalDirection.Backward) > 0)
                run.SiblingInlines.InsertBefore(SplitAt(run, at), c);
            else if (at.Parent is Run r) { if (at.GetTextRunLength(LogicalDirection.Backward) > 0) r.SiblingInlines.InsertAfter(r, c); else r.SiblingInlines.InsertBefore(r, c); }
            else (at.Paragraph ?? _box.Document.Blocks.OfType<Paragraph>().Last()).Inlines.Add(c);
            _box.EndChange();
        });

        static Run SplitAt(Run run, TextPointer at)
        {
            var tail = new TextRange(at, run.ContentEnd).Text;
            var second = new Run(tail) { FontFamily = run.FontFamily, FontSize = run.FontSize, FontWeight = run.FontWeight, FontStyle = run.FontStyle, Foreground = run.Foreground };
            run.Text = run.Text[..^tail.Length];
            run.SiblingInlines.InsertAfter(run, second);
            return second;
        }
    }

    private void ShowFormat()
    {
        _updating = true;
        var s = _box.Selection;
        bool Has(DependencyProperty p, object v) => Equals(s.GetPropertyValue(p), v);
        _toggles["b"].IsChecked = s.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight w && w.ToOpenTypeWeight() >= 600;
        _toggles["i"].IsChecked = Has(TextElement.FontStyleProperty, FontStyles.Italic);
        _toggles["u"].IsChecked = s.GetPropertyValue(Inline.TextDecorationsProperty) is TextDecorationCollection d && d.Any(x => x.Location == TextDecorationLocation.Underline);
        _toggles["l"].IsChecked = Has(Block.TextAlignmentProperty, TextAlignment.Left);
        _toggles["c"].IsChecked = Has(Block.TextAlignmentProperty, TextAlignment.Center);
        _toggles["r"].IsChecked = Has(Block.TextAlignmentProperty, TextAlignment.Right);
        _toggles["j"].IsChecked = Has(Block.TextAlignmentProperty, TextAlignment.Justify);
        var list = (s.Start.Paragraph?.Parent as ListItem)?.List;
        _toggles["ul"].IsChecked = list?.MarkerStyle is TextMarkerStyle.Disc or TextMarkerStyle.Circle or TextMarkerStyle.Square;
        _toggles["ol"].IsChecked = list?.MarkerStyle is TextMarkerStyle.Decimal;
        _style.SelectedIndex = s.Start.Paragraph is { } p ? Math.Min(4, FlowBridge.GetHeading(p)) : -1;
        Choose(_font, s.GetPropertyValue(TextElement.FontFamilyProperty) is FontFamily f ? f.Source.Split(',')[0].Trim() : null);
        Choose(_size, s.GetPropertyValue(TextElement.FontSizeProperty) is double z ? (Math.Round(z * 72 / 96 * 2) / 2).ToString() : null);

        // Values from the document may be missing from the list (a font that is not installed, an unusual size).
        static void Choose(ComboBox box, string? value)
        {
            if (value is not null && !box.Items.Contains(value)) box.Items.Insert(0, value);
            box.SelectedItem = value;
        }
        _updating = false;
    }

    // ---- output ---------------------------------------------------------------------------------------------------

    protected override async Task WriteAsync(string path)
    {
        var doc = FlowBridge.Read(_box.Document, _page); // needs the interface thread
        var source = _source;
        // Work from a private copy: the target may be the source itself.
        var baseCopy = TempFiles.NewFile(".docx");
        await Task.Run(() =>
        {
            File.Copy(source, baseCopy, true);
            try { DocxWriter.Save(baseCopy, doc, path); }
            finally { TempFiles.DeleteWorkingCopy(baseCopy); }
        });
        if (path.StartsWith(TempFiles.Session, StringComparison.OrdinalIgnoreCase)) return; // snapshot for printing or PDF
        // Paragraph ids refer to the file on disk, so continue from the version that was just written.
        if (_ownsSource) TempFiles.DeleteWorkingCopy(_source);
        _source = TempFiles.NewFile(".docx");
        _ownsSource = true;
        File.Copy(path, _source);
        Rebind(DocxReader.Read(_source));
    }

    /// <summary>Gives the paragraphs on screen the ids they received in the saved file, without touching the text or the undo history.</summary>
    private void Rebind(RichDocument saved)
    {
        var screen = new List<TextElement>();
        void Collect(IEnumerable<Block> blocks)
        {
            foreach (var b in blocks)
            {
                if (b is Paragraph) screen.Add(b);
                else if (b is List l) foreach (var i in l.ListItems) Collect(i.Blocks);
                else if (b is Table t) { screen.Add(t); foreach (var c in t.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells)) Collect(c.Blocks); }
                else if (b is Section s) Collect(s.Blocks);
            }
        }
        Collect(_box.Document.Blocks);
        var file = new List<string?>();
        void Ids(IEnumerable<Core.Documents.Block> blocks)
        {
            foreach (var b in blocks)
            {
                file.Add(b.SourceId);
                if (b is TableBlock t) foreach (var c in t.Rows.SelectMany(r => r.Cells)) Ids(c.Blocks);
            }
        }
        Ids(saved.Blocks);
        if (screen.Count == file.Count)
        {
            for (var i = 0; i < screen.Count; i++) screen[i].Tag = file[i];
            RebindObjects(saved);
        }
        else Show(saved); // structure differs (for example a pasted object): show exactly what is in the file
    }

    private void RebindObjects(RichDocument saved)
    {
        var tokens = new List<InlineUIContainer>();
        void Walk(DependencyObject o)
        {
            foreach (var c in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>())
            {
                if (c is InlineUIContainer u) tokens.Add(u);
                else if (c is TextElement) Walk(c);
            }
        }
        Walk(_box.Document);
        var objects = new List<Core.Documents.Inline>();
        void Find(IEnumerable<Core.Documents.Block> blocks)
        {
            foreach (var b in blocks)
            {
                if (b is ParagraphBlock p) objects.AddRange(p.Inlines.Where(i => i is not TextRun));
                else if (b is TableBlock t) foreach (var c in t.Rows.SelectMany(r => r.Cells)) Find(c.Blocks);
            }
        }
        Find(saved.Blocks);
        if (tokens.Count != objects.Count) { Show(saved); return; }
        for (var i = 0; i < tokens.Count; i++) FlowBridge.Retag(tokens[i], objects[i]);
    }

    public override void Close() { if (_ownsSource) TempFiles.DeleteWorkingCopy(_source); }
}

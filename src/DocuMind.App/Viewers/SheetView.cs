using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using DocuMind.Core.Sheets;

namespace DocuMind.App.Viewers;

/// <summary>Spreadsheet grid for XLSX, XLS and CSV. Rows are created on demand and columns are virtualised.</summary>
public sealed class SheetView : DocumentView
{
    private const int ExtraRows = 50, ExtraColumns = 6, MaxColumns = 512;

    private readonly DataGrid _grid;
    private readonly StackPanel _top = new();
    private readonly StackPanel _sheets = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _address = new() { Width = 70, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0) };
    private readonly TextBox _formula = new() { MinHeight = 32, Height = 32, Padding = new Thickness(8, 5, 8, 5), Tag = "Hücre değeri ya da formül (=SUM(A1:A5))" };
    private readonly TextBlock _status = new() { Foreground = Ui.Brush("Muted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
    private readonly Dictionary<int, Row> _rows = [];
    private SheetBook _book = null!;
    private int _sheet;

    public override FileCategory Category => Path.GetExtension(FilePath ?? ".xlsx").Equals(".csv", StringComparison.OrdinalIgnoreCase) ? FileCategory.Text : FileCategory.Excel;
    public override bool CanSave => true;
    protected override string NewTitle => "Yeni çalışma kitabı";
    protected override string SaveExtension => FilePath is null ? ".xlsx" : _book.NativeExtension;
    protected override string SaveFilter => _book.IsCsv ? "CSV tablosu (*.csv)|*.csv|Excel çalışma kitabı (*.xlsx)|*.xlsx"
        : _book.NativeExtension == ".xls" ? "Excel 97-2003 (*.xls)|*.xls" : "Excel çalışma kitabı (*.xlsx)|*.xlsx";
    internal SheetBook Book => _book;

    public SheetView()
    {
        _grid = new DataGrid
        {
            EnableColumnVirtualization = true, EnableRowVirtualization = true, SelectionUnit = DataGridSelectionUnit.Cell, SelectionMode = DataGridSelectionMode.Extended, HeadersVisibility = DataGridHeadersVisibility.All, RowHeaderWidth = 52,
            CanUserSortColumns = false, CanUserReorderColumns = false, GridLinesVisibility = DataGridGridLinesVisibility.All, ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader, MinRowHeight = 25, Background = Ui.Brush("Bg")
        };
        VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Recycling);
        _grid.RowHeaderStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridRowHeader))
        {
            Setters =
            {
                new Setter(BackgroundProperty, Ui.Brush("Panel")), new Setter(ForegroundProperty, Ui.Brush("Muted")), new Setter(ContentControl.ContentProperty, new Binding("Number")), new Setter(FontSizeProperty, 12.0),
                new Setter(TemplateProperty, System.Windows.Markup.XamlReader.Parse("""
                    <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="DataGridRowHeader"><Border Background="{TemplateBinding Background}"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border></ControlTemplate>
                    """))
            }
        };
        _grid.CellStyle = new Style(typeof(DataGridCell), (Style)Application.Current.FindResource(typeof(DataGridCell)))
        {
            Setters = { new Setter(TemplateProperty, System.Windows.Markup.XamlReader.Parse("""
                <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="DataGridCell">
                  <Grid Background="Transparent"><ContentPresenter/><Border x:Name="S" Background="{StaticResource AccentSoft}" BorderBrush="{StaticResource Accent}" BorderThickness="1" Visibility="Collapsed" IsHitTestVisible="False"/></Grid>
                  <ControlTemplate.Triggers><Trigger Property="IsSelected" Value="True"><Setter TargetName="S" Property="Visibility" Value="Visible"/></Trigger></ControlTemplate.Triggers>
                </ControlTemplate>
                """.Replace("{StaticResource AccentSoft}", "#33F4CE4B").Replace("{StaticResource Accent}", "#F4CE4B"))) }
        };
        _grid.ColumnHeaderStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader), (Style)Application.Current.FindResource(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader)))
        {
            Setters = { new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Center), new Setter(BorderThicknessProperty, new Thickness(0, 0, 1, 1)), new Setter(HeightProperty, 28.0) }
        };
        _grid.CurrentCellChanged += (_, _) => ShowCurrent();
        _grid.SelectedCellsChanged += (_, _) => ShowSelection();
        _grid.CellEditEnding += (_, e) =>
        {
            if (e.EditAction == DataGridEditAction.Commit && e.EditingElement is TextBox t && e.Row.Item is Row row && !Set(row.Index, e.Column.DisplayIndex, t.Text)) t.Text = _book.Raw(_sheet, row.Index, e.Column.DisplayIndex);
        };
        _grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && _grid.CurrentCell.IsValid && e.OriginalSource is not TextBox) { foreach (var (r, c) in Selected().ToList()) Set(r, c, ""); e.Handled = true; }
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && e.OriginalSource is not TextBox) { Paste(); e.Handled = true; }
        };
        _formula.KeyDown += (_, e) => { if (e.Key == Key.Enter && Current() is { } at) { Set(at.Row, at.Col, _formula.Text); _grid.Focus(); } };

        Button fill = null!;
        fill = Tool("Fill", "Hücre dolgusu", () =>
        {
            var menu = new ContextMenu { PlacementTarget = fill, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var (name, hex) in new[] { ("Sarı", "#FFF2A8"), ("Yeşil", "#C6EFCE"), ("Mavi", "#CFE2F3"), ("Kırmızı", "#F8CBCB"), ("Gri", "#E5E7EB") }) menu.Items.Add(Ui.Item("Fill", name, () => Format(fillColor: hex)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.Item("Close", "Dolguyu kaldır", () => Format(clear: true)));
            menu.IsOpen = true;
        });
        _top.Children.Add(Toolbar(Tool("Bold", "Kalın", () => Toggle(true)), Tool("Italic", "İtalik", () => Toggle(false)), fill, Divider(), Tool("AlignLeft", "Sola hizala", () => Format(align: TextAlign.Left)), Tool("AlignCenter", "Ortala", () => Format(align: TextAlign.Center)),
            Tool("AlignRight", "Sağa hizala", () => Format(align: TextAlign.Right)), Divider(), Tool("Table", "Bu sayfayı CSV olarak dışa aktar", ExportCsv, "CSV'ye aktar")));
        var bar = new DockPanel { Margin = new Thickness(10, 5, 10, 5) };
        DockPanel.SetDock(_address, Dock.Left);
        bar.Children.Add(_address);
        bar.Children.Add(_formula);
        _top.Children.Add(new Border { Child = bar, Background = Ui.Brush("Panel"), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(0, 0, 0, 1) });
        DockPanel.SetDock(_top, Dock.Top);

        var bottom = new DockPanel { Height = 38 };
        DockPanel.SetDock(_status, Dock.Right);
        bottom.Children.Add(_status);
        bottom.Children.Add(new ScrollViewer { Content = _sheets, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var border = new Border { Child = bottom, Background = Ui.Brush("Panel"), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(0, 1, 0, 0) };
        DockPanel.SetDock(border, Dock.Bottom);
        Content = new DockPanel { Children = { _top, border, _grid } };
    }

    public static SheetView CreateNew()
    {
        var v = new SheetView { _book = SheetBook.CreateNew() };
        v.ShowTabs();
        return v;
    }

    public override async Task LoadAsync(string path)
    {
        FilePath = path;
        _book = await Task.Run(() => SheetBook.Open(path));
        ShowTabs();
        if (_book.IsCsv) _top.Children.Insert(0, Notice("CSV yalnızca değerleri saklar. Biçim ve formül kullanmak için “Farklı kaydet” ile XLSX seçin."));
        else if (_book.Merges(_sheet).Count > 0) _top.Children.Insert(0, Notice("Birleştirilmiş hücreler burada ayrı görünür; dosyada, yazdırmada ve PDF'te birleşik kalır."));
    }

    // ---- sheets ---------------------------------------------------------------------------------------------------

    private void ShowTabs()
    {
        _sheets.Children.Clear();
        var names = _book.SheetNames;
        var first = Enumerable.Range(0, names.Count).FirstOrDefault(i => !_book.IsHidden(i));
        for (var i = 0; i < names.Count; i++)
        {
            if (_book.IsHidden(i)) continue;
            var n = i;
            var b = new RadioButton { Content = names[i], Style = Ui.Style("ToolRadio"), Height = 30, Margin = new Thickness(4, 0, 0, 0), IsChecked = i == first };
            b.Click += (_, _) => ShowSheet(n);
            _sheets.Children.Add(b);
        }
        ShowSheet(first);
    }

    private void ShowSheet(int sheet)
    {
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        _sheet = sheet;
        _rows.Clear();
        int rows = _book.RowCount(sheet), cols = _book.ColumnCount(sheet);
        var shown = Math.Min(MaxColumns, Math.Max(cols + ExtraColumns, 12));
        _grid.ItemsSource = null;
        _grid.Columns.Clear();
        for (var c = 0; c < shown; c++)
        {
            var width = c < cols ? _book.ColumnWidth(sheet, c) * 96 / 72 + 6 : 90;
            _grid.Columns.Add(new CellColumn(c) { Header = SheetBook.ColumnName(c), Width = Math.Clamp(width, 30, 500), Visibility = c < cols && _book.ColumnHidden(sheet, c) ? Visibility.Collapsed : Visibility.Visible });
        }
        _grid.ItemsSource = new RowList(this, Math.Max(rows + ExtraRows, 100));
        _status.Text = $"{rows:N0} satır × {cols:N0} sütun" + (cols > MaxColumns ? $" (ilk {MaxColumns} sütun gösteriliyor)" : "");
    }

    /// <summary>Virtual list: the grid asks only for the rows it draws.</summary>
    private sealed class RowList(SheetView owner, int count) : System.Collections.IList
    {
        public object? this[int i] { get => owner.RowAt(i); set => throw new NotSupportedException(); }
        public int Count => count;
        public int IndexOf(object? v) => v is Row r ? r.Index : -1;
        public bool Contains(object? v) => v is Row;
        public bool IsFixedSize => true;
        public bool IsReadOnly => false;
        public bool IsSynchronized => false;
        public object SyncRoot => this;
        public System.Collections.IEnumerator GetEnumerator() { for (var i = 0; i < count; i++) yield return owner.RowAt(i); }
        public void CopyTo(Array a, int at) { for (var i = 0; i < count; i++) a.SetValue(owner.RowAt(i), at + i); }
        public int Add(object? v) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public void Insert(int i, object? v) => throw new NotSupportedException();
        public void Remove(object? v) => throw new NotSupportedException();
        public void RemoveAt(int i) => throw new NotSupportedException();
    }

    private Row RowAt(int i) => _rows.TryGetValue(i, out var r) ? r : _rows[i] = new Row(this, i);

    public sealed class Row(SheetView owner, int index) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public int Index => index;
        public string Number => (index + 1).ToString();
        public CellState this[int column] => new(owner._book.Display(owner._sheet, index, column), owner._book.Look(owner._sheet, index, column), owner._book.IsNumber(owner._sheet, index, column));
        public string RawAt(int column) => owner._book.Raw(owner._sheet, index, column);
        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
    }

    public sealed record CellState(string Text, CellLook Look, bool Number);

    /// <summary>Shows the formatted value and edits the raw one.</summary>
    private sealed class CellColumn(int index) : DataGridColumn
    {
        protected override FrameworkElement GenerateElement(DataGridCell cell, object item)
        {
            var t = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 5, 0) };
            cell.Padding = new Thickness(0);
            var host = new Border { Child = t };
            host.SetBinding(TagProperty, new Binding($"[{index}]"));
            var d = DependencyPropertyDescriptor.FromProperty(TagProperty, typeof(Border));
            void Update(object? s, EventArgs e)
            {
                if (host.Tag is not CellState c) return;
                t.Text = c.Text.ReplaceLineEndings(" ");
                t.FontWeight = c.Look.Bold ? FontWeights.Bold : FontWeights.Normal;
                t.FontStyle = c.Look.Italic ? FontStyles.Italic : FontStyles.Normal;
                t.TextDecorations = c.Look.Underline ? TextDecorations.Underline : null;
                t.TextAlignment = c.Look.Align switch { TextAlign.Center => TextAlignment.Center, TextAlign.Right => TextAlignment.Right, null when c.Number => TextAlignment.Right, _ => TextAlignment.Left };
                host.Background = c.Look.Fill is { } f ? Brush(f) : null;
                // Workbook colours assume white paper: keep them on filled cells, lighten dark ones otherwise.
                t.Foreground = c.Look.Color is { } col && (c.Look.Fill is not null || !Dark(col)) ? Brush(col) : c.Look.Fill is { } fill && !Dark(fill) ? Brushes.Black : Ui.Brush("Text");
            }
            d.AddValueChanged(host, Update);
            host.Unloaded += (_, _) => d.RemoveValueChanged(host, Update);
            host.Loaded += (s, e) => { d.RemoveValueChanged(host, Update); d.AddValueChanged(host, Update); Update(s, e); };
            return host;
        }

        private static readonly Dictionary<string, SolidColorBrush> Brushes_ = [];
        private static SolidColorBrush Brush(string hex)
        {
            if (Brushes_.TryGetValue(hex, out var b)) return b;
            b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return Brushes_[hex] = b;
        }
        private static bool Dark(string hex) => Brush(hex).Color is var c && c.R * 0.3 + c.G * 0.59 + c.B * 0.11 < 130;

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object item) => new TextBox
        {
            Text = (item as Row)?.RawAt(index) ?? "", MinHeight = 0, Padding = new Thickness(3, 1, 3, 1), BorderBrush = Ui.Brush("Accent"), Background = Ui.Brush("Bg")
        };

        protected override object PrepareCellForEdit(FrameworkElement e, RoutedEventArgs args)
        {
            if (e is not TextBox t) return "";
            t.Focus();
            if (args is TextCompositionEventArgs typed && typed.Text.Length > 0 && !char.IsControl(typed.Text[0])) { t.Text = typed.Text; t.CaretIndex = t.Text.Length; } // typing replaces the value
            else t.SelectAll();
            return t.Text;
        }
    }

    // ---- editing --------------------------------------------------------------------------------------------------

    private (int Row, int Col)? Current() => _grid.CurrentCell is { IsValid: true, Item: Row r, Column: { } c } ? (r.Index, c.DisplayIndex) : null;
    private IEnumerable<(int Row, int Col)> Selected() => _grid.SelectedCells.Where(c => c.Item is Row).Select(c => (((Row)c.Item).Index, c.Column.DisplayIndex));

    internal bool Set(int row, int col, string text)
    {
        var ok = Ui.Try("Hücre değeri kaydedilemedi", () =>
        {
            _book.SetValue(_sheet, row, col, text);
            if (!_book.IsModified) return;
            IsModified = true;
            foreach (var r in _rows.Values) r.Refresh(); // formulas elsewhere may depend on this cell
        });
        if (ok) ShowCurrent();
        return ok;
    }

    private void Paste()
    {
        if (Current() is not { } at || !Clipboard.ContainsText()) return;
        var rows = Csv.Parse(Clipboard.GetText().TrimEnd('\r', '\n'), '\t');
        if (rows.Sum(r => (long)r.Length) > 200_000) { Ui.Error("Panodaki tablo tek seferde yapıştırmak için çok büyük."); return; }
        Ui.Try("Yapıştırılamadı", () =>
        {
            for (var r = 0; r < rows.Count; r++)
                for (var c = 0; c < rows[r].Length; c++)
                    if (at.Col + c < _grid.Columns.Count) _book.SetValue(_sheet, at.Row + r, at.Col + c, rows[r][c]);
        });
        IsModified = _book.IsModified;
        foreach (var r in _rows.Values) r.Refresh();
    }

    private void Toggle(bool bold)
    {
        if (Current() is not { } at) return;
        var look = _book.Look(_sheet, at.Row, at.Col);
        if (bold) Format(b: !look.Bold);
        else Format(i: !look.Italic);
    }

    private void Format(bool? b = null, bool? i = null, TextAlign? align = null, string? fillColor = null, bool clear = false)
    {
        var cells = Selected().Take(50_000).ToList();
        if (cells.Count == 0) { Ui.Info("Önce hücre seçin."); return; }
        if (!Ui.Try("Biçim uygulanamadı", () => _book.Format(_sheet, cells, b, i, align, fillColor, clear))) return;
        IsModified = true;
        foreach (var r in _rows.Values) r.Refresh();
    }

    private void ShowCurrent()
    {
        if (Current() is not { } at) return;
        _address.Text = SheetBook.ColumnName(at.Col) + (at.Row + 1);
        if (!_formula.IsKeyboardFocused) _formula.Text = _book.Raw(_sheet, at.Row, at.Col);
        else _formula.Text = _book.Raw(_sheet, at.Row, at.Col);
    }

    /// <summary>Sum and average of the selected numbers, as in a spreadsheet's status bar.</summary>
    private void ShowSelection()
    {
        var size = $"{_book.RowCount(_sheet):N0} satır × {_book.ColumnCount(_sheet):N0} sütun";
        if (_grid.SelectedCells.Count is < 2 or > 20_000) { _status.Text = size; return; }
        var numbers = Selected().Where(c => _book.IsNumber(_sheet, c.Row, c.Col)).Select(c => _book.Number(_sheet, c.Row, c.Col)).ToList();
        _status.Text = numbers.Count == 0 ? size : $"Toplam: {numbers.Sum():N2}   Ortalama: {numbers.Average():N2}   Sayı: {numbers.Count:N0}";
    }

    private void ExportCsv()
    {
        var name = Path.GetFileNameWithoutExtension(FilePath ?? NewTitle);
        if (Ui.PickSave("CSV olarak dışa aktar", Path.Combine(Ui.OutputFolder(), $"{name}.csv"), "CSV tablosu (*.csv)|*.csv") is not { } target) return;
        if (Ui.Try("CSV yazılamadı", () => TextFiles.Write(target, "\uFEFF" + _book.ToCsv(_sheet)))) Ui.Saved("CSV oluşturuldu.", target);
    }

    protected override Task WriteAsync(string path)
    {
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        return Task.Run(() => _book.Save(path));
    }

    protected override async Task<string> SnapshotAsync()
    {
        var modified = IsModified;
        var path = await base.SnapshotAsync();
        IsModified = modified; // saving a temporary copy does not save the document
        return path;
    }

    public override void Close() => _book?.Dispose();
}

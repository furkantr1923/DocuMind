using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.Core.Common;

namespace DocuMind.App.Pages;

/// <summary>Base of the main screens, with builders that keep spacing and typography consistent.</summary>
public abstract class PageBase : UserControl
{
    /// <summary>Called every time the page is shown.</summary>
    public virtual void Entered() { }

    /// <summary>Gives the page a chance to use dropped files. False lets the shell open them in tabs.</summary>
    public virtual bool AcceptFiles(IReadOnlyList<string> files) => false;

    protected static ScrollViewer Scroll(UIElement content, double maxWidth = 1120) => new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
        Content = new Border { Padding = new Thickness(32, 26, 32, 32), MaxWidth = maxWidth, HorizontalAlignment = HorizontalAlignment.Stretch, Child = content }
    };

    protected static StackPanel Stack(params UIElement?[] items)
    {
        var s = new StackPanel();
        foreach (var i in items) if (i is not null) s.Children.Add(i);
        return s;
    }

    protected static StackPanel Row(params UIElement[] items)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var i in items) s.Children.Add(i);
        return s;
    }

    protected static StackPanel Header(string title, string text) => Stack(new TextBlock { Text = title, Style = Ui.Style("H1") }, new TextBlock { Text = text, Style = Ui.Style("Body"), Margin = new Thickness(0, 6, 0, 22), FontSize = 13.5, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left });
    protected static TextBlock H2(string text, double top = 0) => new() { Text = text, Style = Ui.Style("H2"), Margin = new Thickness(0, top, 0, 12) };
    protected static TextBlock Body(string text, double bottom = 0) => new() { Text = text, Style = Ui.Style("Body"), Margin = new Thickness(0, 0, 0, bottom) };
    protected static TextBlock Small(string text, double top = 6) => new() { Text = text, Style = Ui.Style("Small"), Margin = new Thickness(0, top, 0, 0), LineHeight = 17 };
    protected static Border Card(UIElement child, double bottom = 16) => new() { Style = Ui.Style("Card"), Child = child, Margin = new Thickness(0, 0, 0, bottom) };

    protected static StackPanel Field(string label, UIElement input, string? help = null, double bottom = 16)
    {
        var s = Stack(new TextBlock { Text = label, Style = Ui.Style("Label") }, input, help is null ? null : Small(help));
        s.Margin = new Thickness(0, 0, 0, bottom);
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        return s;
    }

    protected static Button Btn(string text, Action click, string style = "ButtonCore", string? icon = null)
    {
        var b = new Button { Content = icon is null ? text : Ui.IconText(icon, text), HorizontalAlignment = HorizontalAlignment.Left };
        if (style != "ButtonCore") b.Style = Ui.Style(style);
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        b.Click += (_, _) => click();
        return b;
    }

    protected static T Gap<T>(T e, double left = 0, double top = 0, double right = 0, double bottom = 0) where T : FrameworkElement
    {
        e.Margin = new Thickness(left, top, right, bottom);
        return e;
    }

    protected static Grid Columns(double gap, params (UIElement Child, GridLength Width)[] items)
    {
        var g = new Grid();
        for (var i = 0; i < items.Length; i++)
        {
            if (i > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = items[i].Width });
            Grid.SetColumn(items[i].Child, i * 2);
            g.Children.Add(items[i].Child);
        }
        return g;
    }

    protected static GridLength Star(double v = 1) => new(v, GridUnitType.Star);

    protected static StackPanel Empty(string icon, string title, string text, UIElement? action = null)
    {
        var s = Stack(new Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(16), Background = Ui.Brush("Raised"), Child = new Icon { Kind = icon, Size = 26, Foreground = Ui.Brush("Muted") } },
            new TextBlock { Text = title, Style = Ui.Style("H2"), Margin = new Thickness(0, 16, 0, 6), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center },
            new TextBlock { Text = text, Style = Ui.Style("Body"), TextAlignment = TextAlignment.Center, MaxWidth = 420 }, action);
        if (action is FrameworkElement f) { f.HorizontalAlignment = HorizontalAlignment.Center; f.Margin = new Thickness(0, 18, 0, 0); }
        s.Margin = new Thickness(20, 40, 20, 40);
        s.VerticalAlignment = VerticalAlignment.Center;
        return s;
    }

    /// <summary>Clickable line for a file or folder with type icon, name, folder and an optional note.</summary>
    protected static Button FileLine(string path, string right, Action open, ContextMenu? menu = null)
    {
        var folder = Directory.Exists(path);
        var category = FileFormats.CategoryOf(path);
        var icon = new Icon { Kind = folder ? "Folder" : Ui.IconOf(category), Size = 20, Foreground = folder ? Ui.Brush("KindFolder") : Ui.ColorOf(category), Margin = new Thickness(2, 0, 14, 0) };
        var note = new TextBlock { Text = right, Foreground = Ui.Brush("Faint"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 4, 0) };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(note, Dock.Right);
        var text = Stack(new TextBlock { Text = Path.GetFileName(path) is { Length: > 0 } n ? n : path, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.Medium },
            new TextBlock { Text = Path.GetDirectoryName(path) ?? "", Foreground = Ui.Brush("Faint"), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        var b = new Button
        {
            Style = Ui.Style("CardBtn"), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(8, 8, 8, 8), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new DockPanel { Children = { icon, note, text } }, ToolTip = path, ContextMenu = menu
        };
        b.Click += (_, _) => open();
        return b;
    }

    /// <summary>Large tile with icon, title and one line of explanation.</summary>
    protected static Button Tile(string icon, string title, string text, Action click, string brush = "Accent")
    {
        var b = new Button
        {
            Style = Ui.Style("CardBtn"), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 12, 12), MinHeight = 118,
            Content = Stack(new Icon { Kind = icon, Size = 22, Foreground = Ui.Brush(brush), HorizontalAlignment = HorizontalAlignment.Left }, new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 12, 0, 4) }, new TextBlock { Text = text, Style = Ui.Style("Small"), LineHeight = 17 })
        };
        System.Windows.Automation.AutomationProperties.SetName(b, title);
        b.Click += (_, _) => click();
        return b;
    }

    protected static AutoGrid Tiles(double minWidth, params UIElement[] items)
    {
        var g = new AutoGrid { MinColumn = minWidth, Margin = new Thickness(0, 0, -12, 0) };
        foreach (var i in items) g.Children.Add(i);
        return g;
    }

    protected static ComboBox Combo<T>(IEnumerable<(T Value, string Text)> items, T selected, Action<T>? changed = null)
    {
        var list = items.ToList();
        var c = new ComboBox { ItemsSource = list.Select(i => i.Text).ToList(), SelectedIndex = Math.Max(0, list.FindIndex(i => Equals(i.Value, selected))), Tag = list };
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) changed?.Invoke(list[c.SelectedIndex].Value); };
        return c;
    }

    protected static T Selected<T>(ComboBox c) => ((List<(T Value, string Text)>)c.Tag)[Math.Max(0, c.SelectedIndex)].Value;

    protected static CheckBox Switch(string text, bool on, Action<bool> changed)
    {
        var c = new CheckBox { Content = text, IsChecked = on, Margin = new Thickness(0, 0, 0, 14) };
        c.Click += (_, _) => changed(c.IsChecked == true);
        return c;
    }

    /// <summary>Folder path with a browse button.</summary>
    protected static DockPanel FolderBox(TextBox box, Action<string>? changed = null)
    {
        box.IsReadOnly = true;
        var b = Btn("Değiştir", () =>
        {
            if (Ui.PickFolder("Klasör seçin", box.Text) is not { } f) return;
            box.Text = f;
            changed?.Invoke(f);
        });
        DockPanel.SetDock(b, Dock.Right);
        return new DockPanel { Children = { Gap(b, 8), box } };
    }
}

/// <summary>Equal columns whose number follows the available width; children in a row share their height.</summary>
public sealed class AutoGrid : Panel
{
    public double MinColumn { get; set; } = 220;
    private int _columns = 1;
    private readonly List<double> _heights = [];

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? MinColumn * 3 : available.Width;
        _columns = Math.Max(1, Math.Min(Math.Max(1, InternalChildren.Count), (int)(width / MinColumn)));
        _heights.Clear();
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Measure(new Size(width / _columns, double.PositiveInfinity));
            if (i % _columns == 0) _heights.Add(0);
            _heights[^1] = Math.Max(_heights[^1], InternalChildren[i].DesiredSize.Height);
        }
        return new Size(width, _heights.Sum());
    }

    protected override Size ArrangeOverride(Size final)
    {
        double w = final.Width / _columns, y = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Arrange(new Rect(i % _columns * w, y, w, _heights[i / _columns]));
            if (i % _columns == _columns - 1) y += _heights[i / _columns];
        }
        return final;
    }
}

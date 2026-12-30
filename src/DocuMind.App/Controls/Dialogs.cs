using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocuMind.App.Services;

namespace DocuMind.App.Controls;

/// <summary>Themed modal window with a title, a body and a row of buttons.</summary>
public class DialogShell : Window
{
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };

    public DialogShell(string title, UIElement body, double width = 440)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        Foreground = Ui.Brush("Text");
        if (Application.Current.MainWindow is { IsLoaded: true } main) Owner = main;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;

        var heading = new TextBlock { Text = title, Style = Ui.Style("H2"), Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Children = { heading, body, _buttons } };
        Content = new Border
        {
            Background = Ui.Brush("Panel"), BorderBrush = Ui.Brush("LineStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(24), Margin = new Thickness(20), Child = panel, Effect = (System.Windows.Media.Effects.Effect)Application.Current.FindResource("PopupShadow")
        };
        MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is Border or TextBlock) DragMove(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; } };
    }

    public Button AddButton(string text, string style, Func<bool> click, bool isDefault = false)
    {
        var b = new Button { Content = text, Style = Ui.Style(style), Margin = new Thickness(10, 0, 0, 0), IsDefault = isDefault, MinWidth = 90 };
        b.Click += (_, _) => { if (click()) DialogResult = true; };
        _buttons.Children.Add(b);
        return b;
    }

    public void AddCancel(string text = "Vazgeç")
    {
        var b = new Button { Content = text, MinWidth = 90, IsCancel = true };
        _buttons.Children.Insert(0, b);
    }

    protected static readonly Style Default = (Style)Application.Current.FindResource("ButtonCore");
}

public static class Ask
{
    public static bool Confirm(string title, string text, string ok, bool danger = false)
    {
        var d = new DialogShell(title, new TextBlock { Text = text, Style = Ui.Style("Body") });
        d.AddCancel();
        d.AddButton(ok, danger ? "DangerBtn" : "Primary", () => true, !danger);
        return d.ShowDialog() == true;
    }

    /// <returns>true = save, false = discard, null = stay.</returns>
    public static bool? SaveChanges(string name)
    {
        bool? answer = null;
        var d = new DialogShell("Değişiklikler kaydedilsin mi?", new TextBlock { Text = $"“{name}” üzerinde kaydedilmemiş değişiklikler var.", Style = Ui.Style("Body") }, 480);
        d.AddCancel();
        d.AddButton("Kaydetme", "DangerBtn", () => { answer = false; return true; });
        d.AddButton("Kaydet", "Primary", () => { answer = true; return true; }, true);
        d.ShowDialog();
        return answer;
    }

    /// <param name="validate">Returns the problem in Turkish, or null when the text is fine.</param>
    public static string? Text(string title, string label, string value = "", string ok = "Tamam", bool multiline = false, Func<string, string?>? validate = null)
    {
        var box = new TextBox { Text = value };
        if (multiline)
        {
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.Height = 110;
            box.VerticalContentAlignment = VerticalAlignment.Top;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        var problem = new TextBlock { Style = Ui.Style("Small"), Foreground = Ui.Brush("Danger"), Margin = new Thickness(0, 6, 0, 0) };
        var d = new DialogShell(title, new StackPanel { Children = { new TextBlock { Text = label, Style = Ui.Style("Label") }, box, problem } });
        d.AddCancel();
        d.AddButton(ok, "Primary", () =>
        {
            problem.Text = validate?.Invoke(box.Text) ?? "";
            return problem.Text.Length == 0;
        }, !multiline);
        d.Loaded += (_, _) =>
        {
            box.Focus();
            var dot = value.LastIndexOf('.');
            box.Select(0, dot > 0 ? dot : value.Length);
        };
        return d.ShowDialog() == true ? box.Text : null;
    }

    public static string? Password(string fileName, bool wrong)
    {
        var box = new PasswordBox();
        var d = new DialogShell("Parola gerekli", new StackPanel
        {
            Children =
            {
                new TextBlock { Text = wrong ? "Parola yanlış. Yeniden deneyin." : $"“{fileName}” parola ile korunuyor.", Style = Ui.Style("Body"), Foreground = Ui.Brush(wrong ? "Danger" : "Muted"), Margin = new Thickness(0, 0, 0, 12) }, box
            }
        });
        d.AddCancel();
        d.AddButton("Aç", "Primary", () => box.Password.Length > 0, true);
        d.Loaded += (_, _) => box.Focus();
        return d.ShowDialog() == true ? box.Password : null;
    }

    /// <summary>Explains that content is about to leave the computer. Returns consent and whether to remember it.</summary>
    public static (bool Ok, bool Remember) SendToAi(string provider, string terms, int characters)
    {
        var remember = new CheckBox { Content = $"{provider} için bir daha sorma", Margin = new Thickness(0, 16, 0, 0) };
        var d = new DialogShell("Belge metni internete gönderilecek", new StackPanel
        {
            Children =
            {
                new TextBlock { Text = $"Özet için belgenin metni (yaklaşık {characters:N0} karakter) {provider} servisine gönderilecek. Dosyanın kendisi, adı ve diğer belgeleriniz gönderilmez.", Style = Ui.Style("Body") },
                new TextBlock { Text = terms, Style = Ui.Style("Small"), Margin = new Thickness(0, 10, 0, 0), LineHeight = 17 }, remember
            }
        }, 520);
        d.AddCancel();
        d.AddButton("Gönder ve özetle", "Primary", () => true, true);
        return (d.ShowDialog() == true, remember.IsChecked == true);
    }

    /// <summary>PNG of a drawn or chosen signature, or null.</summary>
    public static byte[]? Signature()
    {
        var ink = new InkCanvas
        {
            Background = Brushes.White, Height = 190,
            DefaultDrawingAttributes = new DrawingAttributes { Color = Color.FromRgb(0x14, 0x2B, 0x6B), Width = 2.8, Height = 2.8, FitToCurve = true, IgnorePressure = false }
        };
        byte[]? result = null;
        DialogShell d = null!;
        var clear = new Button { Content = Ui.IconText("Undo", "Temizle", 14), Style = Ui.Style("Ghost"), Height = 32 };
        clear.Click += (_, _) => ink.Strokes.Clear();
        var file = new Button { Content = Ui.IconText("Image", "Görselden al", 14), Style = Ui.Style("Ghost"), Height = 32 };
        file.Click += (_, _) =>
        {
            if (Ui.PickFiles("İmza görseli seçin", Ui.ImageFilter, false) is not [var path]) return;
            Ui.Try("İmza görseli okunamadı", () =>
            {
                using var bmp = Core.Documents.Images.Load(path);
                using var image = SkiaSharp.SKImage.FromBitmap(bmp);
                result = image.Encode().ToArray();
                d.DialogResult = true;
            });
        };
        d = new DialogShell("İmza ekle", new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "Kutunun içine fareyle ya da kalemle imzanızı çizin. Ardından sayfada yerleştirmek istediğiniz noktaya tıklayın.", Style = Ui.Style("Body"), Margin = new Thickness(0, 0, 0, 12) },
                new Border { Child = ink, CornerRadius = new CornerRadius(8), BorderBrush = Ui.Brush("LineStrong"), BorderThickness = new Thickness(1), ClipToBounds = true },
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { clear, file } },
                new TextBlock { Text = "Bu, görsel bir imzadır; sertifikalı elektronik imza yerine geçmez.", Style = Ui.Style("Small"), Margin = new Thickness(0, 8, 0, 0) }
            }
        }, 560);
        d.AddCancel();
        d.AddButton("Kullan", "Primary", () =>
        {
            if (ink.Strokes.Count == 0) return false;
            result = RenderInk(ink.Strokes);
            return true;
        });
        return d.ShowDialog() == true ? result : null;
    }

    internal static byte[] RenderInk(StrokeCollection strokes)
    {
        var b = strokes.GetBounds();
        b.Inflate(4, 4);
        const double scale = 4;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.PushTransform(new TranslateTransform(-b.X, -b.Y));
            strokes.Draw(dc);
        }
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(b.Width * scale), (int)Math.Ceiling(b.Height * scale), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
        using var ms = new MemoryStream();
        png.Save(ms);
        return ms.ToArray();
    }
}

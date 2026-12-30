using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DocuMind.App.Services;

namespace DocuMind.App.Controls;

/// <summary>Progress card. It appears only when the work takes longer than a moment, to avoid flicker.</summary>
public sealed class BusyPanel : Border
{
    private readonly TextBlock _text = new() { Style = Ui.Style("Body"), Margin = new Thickness(0, 4, 0, 0), Text = "Lütfen bekleyin…" };
    private readonly ProgressBar _bar = new() { Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed };

    public BusyPanel(string title, CancellationTokenSource cancel)
    {
        Style = Ui.Style("Card");
        Width = 420;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Visibility = Visibility.Hidden;
        var stop = new Button { Content = "İptal", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        stop.Click += (_, _) => { stop.IsEnabled = false; _text.Text = "İptal ediliyor…"; cancel.Cancel(); };

        var spinner = new Ellipse
        {
            Width = 30, Height = 30, Stroke = Ui.Brush("Accent"), StrokeThickness = 3, StrokeDashArray = [18, 12], StrokeDashCap = PenLineCap.Round,
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform(), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top
        };
        spinner.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
        Unloaded += (_, _) => spinner.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, null);
        DockPanel.SetDock(spinner, Dock.Left);
        Child = new StackPanel
        {
            Children =
            {
                new DockPanel { Children = { spinner, new StackPanel { Children = { new TextBlock { Text = title, Style = Ui.Style("H2"), TextTrimming = TextTrimming.CharacterEllipsis }, _text } } } }, _bar, stop
            }
        };
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        t.Tick += (_, _) => { t.Stop(); Visibility = Visibility.Visible; };
        t.Start();
    }

    public void Report(BusyProgress p)
    {
        if (p.Value >= 0)
        {
            _bar.Visibility = Visibility.Visible;
            _bar.Value = p.Value;
            if (p.Text is null) _text.Text = $"%{p.Value * 100:0} tamamlandı";
        }
        if (p.Text is not null) _text.Text = p.Text;
    }
}

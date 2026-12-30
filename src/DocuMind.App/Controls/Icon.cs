using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace DocuMind.App.Controls;

/// <summary>Draws a 24×24 stroke icon by name in the inherited text colour.</summary>
public sealed class Icon : FrameworkElement
{
    private static readonly ConcurrentDictionary<string, Geometry> Cache = new();

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(object), typeof(Icon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(Icon),
        new FrameworkPropertyMetadata(18.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(Icon),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FilledProperty = DependencyProperty.Register(nameof(Filled), typeof(bool), typeof(Icon),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>A key of <see cref="IconData.Paths"/>; typed as object so that Tag can be bound to it.</summary>
    public object? Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public bool Filled { get => (bool)GetValue(FilledProperty); set => SetValue(FilledProperty, value); }

    public Icon() => IsHitTestVisible = false;

    protected override Size MeasureOverride(Size available) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        if (Kind is not string kind || !IconData.Paths.TryGetValue(kind, out var data)) return;
        var geometry = Cache.GetOrAdd(data, d =>
        {
            Geometry g;
            try { g = Geometry.Parse(d); }
            catch (FormatException) { g = Geometry.Empty; } // a bad icon must not break the screen
            if (g.CanFreeze) g.Freeze();
            return g;
        });
        var pen = new Pen(Foreground, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.PushTransform(new TranslateTransform((ActualWidth - Size) / 2, (ActualHeight - Size) / 2));
        dc.PushTransform(new ScaleTransform(Size / 24, Size / 24));
        dc.DrawGeometry(Filled ? Foreground : null, pen, geometry);
        dc.Pop();
        dc.Pop();
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DocuMind.App.Services;
using DocuMind.Core.Common;

namespace DocuMind.App.Controls;

/// <summary>A page or slide preview that is rendered when it scrolls into view.</summary>
public sealed class PageThumb : Grid
{
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly Func<int, (byte[] Pixels, int Width, int Height)> _render;
    private bool _requested;

    public int Index { get; }

    public PageThumb(int index, double width, double aspect, Func<int, (byte[], int, int)> render)
    {
        Index = index;
        _render = render;
        Width = width;
        Height = width * aspect;
        Background = Brushes.White;
        Children.Add(_image);
        Loaded += async (_, _) =>
        {
            if (_requested) return;
            _requested = true;
            await RefreshAsync();
        };
    }

    public async Task RefreshAsync()
    {
        try
        {
            var r = await Task.Run(() => _render(Index));
            _image.Source = Ui.Bitmap(r.Pixels, r.Width, r.Height);
        }
        catch (Exception e) when (e is ObjectDisposedException or DocuMindException) { }
        catch (Exception e) { Log.Error("Önizleme çizilemedi", e); }
    }
}

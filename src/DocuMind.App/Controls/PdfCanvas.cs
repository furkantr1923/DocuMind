using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocuMind.App.Services;
using DocuMind.Core.Common;
using DocuMind.Core.Pdf;

namespace DocuMind.App.Controls;

public enum PdfTool { Select, Highlight, Comment, Note, Text, Signature }

/// <summary>
/// Continuous page view. Only pages near the viewport are rendered, on a background thread, and a small cache is kept,
/// so memory use does not depend on the length of the document.
/// </summary>
public sealed class PdfCanvas : FrameworkElement, IScrollInfo
{
    private const double Gap = 14, Pad = 20, ToDip = 96.0 / 72;
    private const int CachePages = 8;

    private sealed record Cached(BitmapSource Image, double Scale);

    private PdfFile? _pdf;
    private PageSize[] _sizes = [];
    private double[] _tops = [];
    private double _zoom = 1, _extentW, _extentH, _x, _y;
    private Size _view;
    private readonly Dictionary<int, Cached> _cache = [];
    private readonly LinkedList<int> _recent = new();
    private readonly Dictionary<int, PdfChar[]> _chars = [];
    private CancellationTokenSource _render = new();
    private bool _rendering;

    private (int Page, int Char)? _from, _to;
    private bool _dragging;
    private Point? _cursor;
    private IReadOnlyList<PdfSearchHit> _hits = [];
    private int _hit = -1;

    public PdfTool Tool { get => _tool; set { _tool = value; Cursor = value == PdfTool.Select ? null : Cursors.Cross; InvalidateVisual(); } }
    private PdfTool _tool;

    /// <summary>Size of the signature preview, in points.</summary>
    public Size GhostSize { get; set; }
    public ImageSource? Ghost { get; set; }

    public event Action? ViewChanged;
    public event Action? SelectionFinished;
    public event Action<int, double, double>? PointPicked;
    public event Action<int, double, double>? DoubleClicked;

    public PdfCanvas()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Unloaded += (_, _) => { _render.Cancel(); };
        Loaded += (_, _) => { if (_render.IsCancellationRequested) _render = new(); InvalidateVisual(); };
    }

    // ---- document and zoom ----------------------------------------------------------------------------------------

    public void SetDocument(PdfFile pdf)
    {
        _render.Cancel();
        _render = new CancellationTokenSource();
        _rendering = false;
        _pdf = pdf;
        _cache.Clear();
        _recent.Clear();
        _chars.Clear();
        _hits = [];
        _hit = -1;
        ClearSelection();
        _sizes = Enumerable.Range(0, pdf.PageCount).Select(pdf.GetPageSize).ToArray();
        Relayout();
    }

    public double Zoom
    {
        get => _zoom;
        set => ZoomAt(value, new Point(_view.Width / 2, 0));
    }

    private void ZoomAt(double value, Point anchor)
    {
        value = Math.Clamp(value, 0.1, 6);
        if (Math.Abs(value - _zoom) < 0.0005) return;
        var k = value / _zoom;
        double ax = _x + anchor.X, ay = _y + anchor.Y;
        _zoom = value;
        Relayout();
        SetHorizontalOffset(ax * k - anchor.X);
        SetVerticalOffset(ay * k - anchor.Y);
        ViewChanged?.Invoke();
    }

    /// <summary>Zoom that makes the current page fill the viewport width (or the whole page visible).</summary>
    public double FitZoom(bool wholePage)
    {
        if (_sizes.Length == 0 || _view.Width <= 0) return 1;
        var s = _sizes[Math.Min(CurrentPage, _sizes.Length - 1)];
        var w = (_view.Width - 2 * Pad) / (s.Width * ToDip);
        return Math.Clamp(wholePage ? Math.Min(w, (_view.Height - 2 * Gap) / (s.Height * ToDip)) : w, 0.1, 6);
    }

    private double Scale => _zoom * ToDip;

    private void Relayout()
    {
        _tops = new double[_sizes.Length];
        double y = Gap, w = 0;
        for (var i = 0; i < _sizes.Length; i++)
        {
            _tops[i] = y;
            y += _sizes[i].Height * Scale + Gap;
            w = Math.Max(w, _sizes[i].Width * Scale);
        }
        _extentH = y;
        _extentW = w + 2 * Pad;
        SetVerticalOffset(_y);
        SetHorizontalOffset(_x);
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateVisual();
    }

    private Rect PageRect(int i)
    {
        double w = _sizes[i].Width * Scale, h = _sizes[i].Height * Scale;
        var left = _extentW <= _view.Width ? (_view.Width - w) / 2 : (_extentW - w) / 2 - _x;
        return new Rect(Math.Round(left), Math.Round(_tops[i] - _y), w, h);
    }

    private int PageAtOffset(double y)
    {
        var i = Array.BinarySearch(_tops, y);
        return Math.Clamp(i >= 0 ? i : ~i - 1, 0, Math.Max(0, _tops.Length - 1));
    }

    public int CurrentPage => _tops.Length == 0 ? 0 : PageAtOffset(_y + _view.Height * 0.35);

    public void GoToPage(int page, double viewY = 0)
    {
        if (page < 0 || page >= _tops.Length) return;
        SetVerticalOffset(_tops[page] + viewY * Scale - (viewY > 0 ? _view.Height * 0.35 : Gap / 2));
    }

    // ---- rendering ------------------------------------------------------------------------------------------------

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Ui.Brush("Bg"), null, new Rect(RenderSize));
        if (_pdf is null || _tops.Length == 0) return;
        var first = PageAtOffset(_y);
        var sel = SelectionRange();
        for (var i = first; i < _tops.Length && _tops[i] - _y < _view.Height; i++)
        {
            var r = PageRect(i);
            dc.DrawRectangle(ShadowBrush, null, new Rect(r.X + 2, r.Y + 3, r.Width + 1, r.Height + 1));
            dc.DrawRectangle(Brushes.White, null, r);
            if (_cache.TryGetValue(i, out var c)) dc.DrawImage(c.Image, r);

            dc.PushClip(new RectangleGeometry(r));
            for (var h = 0; h < _hits.Count; h++)
                if (_hits[h].Page == i)
                    foreach (var q in Lines(i, _hits[h].Start, _hits[h].Length)) dc.DrawRectangle(h == _hit ? CurrentHit : OtherHit, null, ToScreen(r, q));
            if (sel is { } s && i >= s.From.Page && i <= s.To.Page)
            {
                var chars = Chars(i);
                int a = i == s.From.Page ? s.From.Char : 0, b = i == s.To.Page ? s.To.Char : chars.Length;
                if (b > a) foreach (var q in PdfFile.LineRects(chars.AsSpan(a, b - a))) dc.DrawRectangle(_tool == PdfTool.Highlight ? OtherHit : SelectionBrush, null, ToScreen(r, q));
            }
            dc.Pop();
        }
        if (Ghost is not null && _tool == PdfTool.Signature && _cursor is { } p && PageAt(p) is { } at)
        {
            dc.PushOpacity(0.7);
            dc.DrawImage(Ghost, new Rect(p.X, p.Y, GhostSize.Width * Scale, GhostSize.Height * Scale));
            dc.Pop();
            _ = at;
        }
        RequestRender();
    }

    private static readonly Brush ShadowBrush = Frozen(Color.FromArgb(0x60, 0, 0, 0));
    private static readonly Brush SelectionBrush = Frozen(Color.FromArgb(0x55, 0x3B, 0x82, 0xF6));
    private static readonly Brush OtherHit = Frozen(Color.FromArgb(0x66, 0xF4, 0xCE, 0x4B));
    private static readonly Brush CurrentHit = Frozen(Color.FromArgb(0x99, 0xF5, 0x8A, 0x2B));
    private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private Rect ToScreen(Rect page, ViewRect v) => new(page.X + v.X * Scale, page.Y + v.Y * Scale, v.Width * Scale, v.Height * Scale);

    private async void RequestRender()
    {
        if (_rendering || _pdf is null) return;
        _rendering = true;
        var ct = _render.Token;
        try
        {
            while (!ct.IsCancellationRequested && NextMissing() is { } page)
            {
                var pdf = _pdf;
                var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
                var scale = Scale;
                var r = await Task.Run(() => pdf.Render(page, scale * dpi), ct);
                if (ct.IsCancellationRequested) return;
                _cache[page] = new Cached(Ui.Bitmap(r.Bgra, r.Width, r.Height), scale);
                _recent.Remove(page);
                _recent.AddFirst(page);
                while (_recent.Count > CachePages) { _cache.Remove(_recent.Last!.Value); _recent.RemoveLast(); }
                _rendering = true;
                InvalidateVisual();
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e) { Log.Error("PDF sayfası çizilemedi", e); return; } // keep the flag: do not retry forever
        finally { if (!ct.IsCancellationRequested) _rendering = false; }
    }

    /// <summary>Visible pages first, then the next one.</summary>
    private int? NextMissing()
    {
        if (_tops.Length == 0 || _view.Height <= 0) return null;
        int first = PageAtOffset(_y), last = PageAtOffset(_y + _view.Height);
        for (var i = first; i <= Math.Min(last + 1, _tops.Length - 1); i++)
            if (i - first < CachePages && (!_cache.TryGetValue(i, out var c) || Math.Abs(c.Scale - Scale) > 0.001)) return i;
        return null;
    }

    // ---- text -----------------------------------------------------------------------------------------------------

    private PdfChar[] Chars(int page)
    {
        if (!_chars.TryGetValue(page, out var c))
        {
            if (_chars.Count > 60) _chars.Clear();
            try { _chars[page] = c = _pdf!.GetChars(page); }
            catch (DocuMindException) { _chars[page] = c = []; }
        }
        return c;
    }

    private List<ViewRect> Lines(int page, int start, int length)
    {
        var chars = Chars(page);
        return start + length <= chars.Length ? PdfFile.LineRects(chars.AsSpan(start, length)) : [];
    }

    private ((int Page, int Char) From, (int Page, int Char) To)? SelectionRange()
    {
        if (_from is not { } a || _to is not { } b || a == b) return null;
        return a.CompareTo(b) <= 0 ? (a, b) : (b, a);
    }

    public bool HasSelection => SelectionRange() is not null;

    public string SelectedText
    {
        get
        {
            if (SelectionRange() is not { } s) return "";
            var parts = new List<string>();
            for (var i = s.From.Page; i <= s.To.Page; i++)
            {
                var c = Chars(i);
                int a = i == s.From.Page ? s.From.Char : 0, b = i == s.To.Page ? s.To.Char : c.Length;
                if (b > a) parts.Add(PdfFile.TextOf(c.AsSpan(a, b - a)));
            }
            return string.Join("\r\n", parts);
        }
    }

    /// <summary>Selected line rectangles per page.</summary>
    public List<(int Page, List<ViewRect> Lines)> SelectedLines()
    {
        var list = new List<(int, List<ViewRect>)>();
        if (SelectionRange() is not { } s) return list;
        for (var i = s.From.Page; i <= s.To.Page; i++)
        {
            int a = i == s.From.Page ? s.From.Char : 0, b = i == s.To.Page ? s.To.Char : Chars(i).Length;
            if (Lines(i, a, b - a) is { Count: > 0 } lines) list.Add((i, lines));
        }
        return list;
    }

    public void ClearSelection() { _from = _to = null; InvalidateVisual(); }
    public void SelectAll()
    {
        if (_sizes.Length == 0) return;
        _from = (0, 0);
        _to = (_sizes.Length - 1, Chars(_sizes.Length - 1).Length);
        InvalidateVisual();
    }

    internal void SelectRange(int page, int from, int to) { _from = (page, from); _to = (page, to); InvalidateVisual(); }

    public void ShowHits(IReadOnlyList<PdfSearchHit> hits, int current)
    {
        _hits = hits;
        _hit = current;
        if (current >= 0 && current < hits.Count)
        {
            var h = hits[current];
            var y = Lines(h.Page, h.Start, h.Length) is [var line, ..] ? line.Y : 0;
            var top = _tops[h.Page] + y * Scale;
            if (top < _y + 20 || top > _y + _view.Height - 60) GoToPage(h.Page, Math.Max(1, y));
        }
        InvalidateVisual();
    }

    private (int Page, double X, double Y)? PageAt(Point p, bool nearest = false)
    {
        if (_tops.Length == 0) return null;
        var i = PageAtOffset(_y + p.Y);
        var r = PageRect(i);
        if (!nearest && !r.Contains(p)) return null;
        return (i, (p.X - r.X) / Scale, (p.Y - r.Y) / Scale);
    }

    /// <summary>Index of the caret position closest to a point, by line first and then by letter.</summary>
    private (int, int)? CaretAt(Point p)
    {
        if (PageAt(p, true) is not { } at) return null;
        var chars = Chars(at.Page);
        int best = -1;
        var bestScore = double.MaxValue;
        for (var i = 0; i < chars.Length; i++)
        {
            var b = chars[i].Box;
            if (b.Width <= 0) continue;
            var dy = at.Y < b.Y ? b.Y - at.Y : at.Y > b.Bottom ? at.Y - b.Bottom : 0;
            var dx = at.X < b.X ? b.X - at.X : at.X > b.Right ? at.X - b.Right : 0;
            var score = dy * 20 + dx;
            if (score < bestScore) (bestScore, best) = (score, i);
        }
        if (best < 0) return (at.Page, 0);
        var box = chars[best].Box;
        return (at.Page, at.X > box.X + box.Width / 2 ? best + 1 : best);
    }

    private bool OverText(Point p) => PageAt(p) is { } at && Chars(at.Page).Any(c => c.Box.Contains(at.X, at.Y));

    // ---- mouse and keyboard ---------------------------------------------------------------------------------------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        if (_tool is PdfTool.Note or PdfTool.Text or PdfTool.Signature)
        {
            if (PageAt(p) is { } at) PointPicked?.Invoke(at.Page, at.X, at.Y);
            return;
        }
        if (e.ClickCount == 2)
        {
            if (PageAt(p) is { } hit) DoubleClicked?.Invoke(hit.Page, hit.X, hit.Y);
            if (CaretAt(p) is { } c && Chars(c.Item1) is { Length: > 0 } chars)
            {
                int a = Math.Min(c.Item2, chars.Length - 1), b = a;
                while (a > 0 && char.IsLetterOrDigit(chars[a - 1].Value)) a--;
                while (b < chars.Length && char.IsLetterOrDigit(chars[b].Value)) b++;
                (_from, _to) = ((c.Item1, a), (c.Item1, b));
                InvalidateVisual();
                if (b > a) SelectionFinished?.Invoke();
            }
            return;
        }
        _from = _to = CaretAt(p);
        _dragging = CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        _cursor = p;
        if (_dragging)
        {
            _to = CaretAt(p);
            if (p.Y < 0) SetVerticalOffset(_y - 24);
            else if (p.Y > _view.Height) SetVerticalOffset(_y + 24);
            InvalidateVisual();
        }
        else if (_tool == PdfTool.Select) Cursor = OverText(p) ? Cursors.IBeam : null;
        else if (_tool == PdfTool.Signature) InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e) { _cursor = null; if (_tool == PdfTool.Signature) InvalidateVisual(); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        if (HasSelection) SelectionFinished?.Invoke();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        ZoomAt(_zoom * (e.Delta > 0 ? 1.12 : 1 / 1.12), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.C when ctrl: if (HasSelection) CopyRequested?.Invoke(); break;
            case Key.A when ctrl: SelectAll(); break;
            case Key.OemPlus or Key.Add when ctrl: Zoom *= 1.12; break;
            case Key.OemMinus or Key.Subtract when ctrl: Zoom /= 1.12; break;
            case Key.Down: LineDown(); break;
            case Key.Up: LineUp(); break;
            case Key.PageDown or Key.Space: PageDown(); break;
            case Key.PageUp: PageUp(); break;
            case Key.Right: GoToPage(CurrentPage + 1); break;
            case Key.Left: GoToPage(CurrentPage - 1); break;
            case Key.Home: SetVerticalOffset(0); break;
            case Key.End: SetVerticalOffset(_extentH); break;
            default: e.Handled = false; break;
        }
    }

    public event Action? CopyRequested;

    // ---- IScrollInfo ----------------------------------------------------------------------------------------------

    protected override Size MeasureOverride(Size available)
        => new(double.IsInfinity(available.Width) ? 400 : available.Width, double.IsInfinity(available.Height) ? 400 : available.Height);

    protected override Size ArrangeOverride(Size final)
    {
        if (final != _view)
        {
            _view = final;
            SetVerticalOffset(_y);
            SetHorizontalOffset(_x);
            ScrollOwner?.InvalidateScrollInfo();
            ViewportResized?.Invoke();
        }
        return final;
    }

    public event Action? ViewportResized;

    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _extentW;
    public double ExtentHeight => _extentH;
    public double ViewportWidth => _view.Width;
    public double ViewportHeight => _view.Height;
    public double HorizontalOffset => _x;
    public double VerticalOffset => _y;
    public ScrollViewer? ScrollOwner { get; set; }

    public void SetVerticalOffset(double v)
    {
        v = Math.Clamp(double.IsNaN(v) ? 0 : v, 0, Math.Max(0, _extentH - _view.Height));
        if (v == _y) return;
        _y = v;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public void SetHorizontalOffset(double v)
    {
        v = Math.Clamp(double.IsNaN(v) ? 0 : v, 0, Math.Max(0, _extentW - _view.Width));
        if (v == _x) return;
        _x = v;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateVisual();
    }

    public void LineUp() => SetVerticalOffset(_y - 40);
    public void LineDown() => SetVerticalOffset(_y + 40);
    public void LineLeft() => SetHorizontalOffset(_x - 40);
    public void LineRight() => SetHorizontalOffset(_x + 40);
    public void PageUp() => SetVerticalOffset(_y - _view.Height * 0.9);
    public void PageDown() => SetVerticalOffset(_y + _view.Height * 0.9);
    public void PageLeft() => SetHorizontalOffset(_x - _view.Width * 0.9);
    public void PageRight() => SetHorizontalOffset(_x + _view.Width * 0.9);
    public void MouseWheelUp() => SetVerticalOffset(_y - 110);
    public void MouseWheelDown() => SetVerticalOffset(_y + 110);
    public void MouseWheelLeft() => LineLeft();
    public void MouseWheelRight() => LineRight();
    public Rect MakeVisible(Visual visual, Rect rectangle) => rectangle;
}

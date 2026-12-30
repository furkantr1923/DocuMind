using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocuMind.App.Controls;
using DocuMind.Core.Common;
using Microsoft.Win32;

namespace DocuMind.App.Services;

public sealed record BusyProgress(double Value, string? Text = null);

/// <summary>Shared interface helpers: dialogs, notifications and guarded background work.</summary>
public static class Ui
{
    public static MainWindow Main => (MainWindow)Application.Current.MainWindow;
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
    public static Style Style(string key) => (Style)Application.Current.FindResource(key);

    // ---- notifications ----
    public static void Success(string text, string? action = null, Action? run = null) => Main.Toast("Success", text, action, run);
    public static void Info(string text, string? action = null, Action? run = null) => Main.Toast("Info", text, action, run);
    public static void Error(string text) => Main.Toast("Error", text, null, null);
    public static void Error(Exception e, string context)
    {
        if (e is OperationCanceledException) { Info("İşlem iptal edildi."); return; }
        Log.Error(context, e);
        Error(ErrorText.Describe(e));
    }

    /// <summary>Success message for created files, with a button that shows them in Explorer.</summary>
    public static void Saved(string text, string path) => Success(text, "Klasörde göster", () => ShowInFolder(path));

    /// <summary>
    /// Runs work off the interface thread behind a progress panel with a cancel button. Any failure becomes a readable
    /// notification, so a single bad document can never take the application down.
    /// </summary>
    public static Task<bool> Run(string title, Action<IProgress<double>, CancellationToken> work)
        => Run(title, (p, ct) => Task.Run(() => work(new Relay(v => p.Report(new BusyProgress(v))), ct), ct));

    public static async Task<bool> Run(string title, Func<IProgress<BusyProgress>, CancellationToken, Task> work)
    {
        using var cancel = new CancellationTokenSource();
        var panel = Main.BeginBusy(title, cancel);
        try
        {
            await work(new Progress<BusyProgress>(panel.Report), cancel.Token);
            return true;
        }
        catch (Exception e)
        {
            Error(e, title);
            return false;
        }
        finally { Main.EndBusy(panel); }
    }

    private sealed class Relay(Action<double> report) : IProgress<double>
    {
        private double _last = -1;
        public void Report(double value)
        {
            if (value < 1 && Math.Abs(value - _last) < 0.005) return; // do not flood the dispatcher
            _last = value;
            report(value);
        }
    }

    /// <summary>For quick synchronous commands such as button clicks.</summary>
    public static bool Try(string context, Action action)
    {
        try { action(); return true; }
        catch (Exception e) { Error(e, context); return false; }
    }

    // ---- file dialogs ----
    private static string? _lastFolder;

    public static string[] PickFiles(string title, string filter, bool many = true)
    {
        var d = new OpenFileDialog { Title = title, Filter = filter, Multiselect = many, InitialDirectory = _lastFolder ?? "" };
        if (d.ShowDialog(Main) != true) return [];
        _lastFolder = Path.GetDirectoryName(d.FileName);
        return d.FileNames;
    }

    public static string? PickSave(string title, string suggestedPath, string filter)
    {
        var folder = Path.GetDirectoryName(suggestedPath);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) folder = OutputFolder();
        // The Windows dialog asks before replacing an existing file.
        var d = new SaveFileDialog { Title = title, FileName = Path.GetFileName(suggestedPath), InitialDirectory = folder, Filter = filter, OverwritePrompt = true, AddExtension = true };
        return d.ShowDialog(Main) == true ? d.FileName : null;
    }

    public static string? PickFolder(string title, string? start = null)
    {
        var d = new OpenFolderDialog { Title = title, InitialDirectory = start is not null && Directory.Exists(start) ? start : "" };
        return d.ShowDialog(Main) == true ? d.FolderName : null;
    }

    public static string OutputFolder()
    {
        var folder = Hub.Store.OutputFolder;
        try { Directory.CreateDirectory(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }
        return folder;
    }

    public const string PdfFilter = "PDF belgesi (*.pdf)|*.pdf";
    public const string ImageFilter = "Görseller|*.png;*.jpg;*.jpeg;*.webp";
    public static string AllFilter { get; } = "Desteklenen belgeler|" + string.Join(";", FileFormats.All.Select(f => "*" + f.Extension)) + "|" + PdfFilter
        + "|Word|*.docx;*.doc|Excel ve CSV|*.xlsx;*.xls;*.csv|PowerPoint|*.pptx;*.ppt|Metin|*.txt;*.md;*.html;*.htm;*.xml|" + ImageFilter + "|Arşivler|*.zip;*.rar|Tüm dosyalar|*.*";

    // ---- shell ----
    public static void ShowInFolder(string path) => Try("Klasör açılamadı", () =>
    {
        if (Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        else Process.Start("explorer.exe", $"/select,\"{path}\"");
    });

    public static void OpenExternally(string path) => Try("Dosya dış programda açılamadı", () => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }));

    /// <summary>Opens a web page in the default browser; only http(s) addresses are allowed.</summary>
    public static void OpenLink(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u is not null) OpenExternally(u.AbsoluteUri);
        else Error("Bu bağlantı güvenlik nedeniyle açılmadı.");
    }

    public static void CopyText(string text)
    {
        if (text.Length == 0) return;
        if (Try("Panoya kopyalanamadı", () => Clipboard.SetDataObject(text, true))) Success("Panoya kopyalandı.");
    }

    // ---- small builders ----
    public static string IconOf(string path) => Directory.Exists(path) ? "Folder" : IconOf(FileFormats.CategoryOf(path));
    public static string IconOf(FileCategory c) => c switch
    {
        FileCategory.Pdf => "Pdf", FileCategory.Word => "Word", FileCategory.Excel => "Excel", FileCategory.PowerPoint => "Slides",
        FileCategory.Text => "Code", FileCategory.Image => "Image", FileCategory.Archive => "Archive", _ => "File"
    };
    public static Brush ColorOf(FileCategory c) => Brush(c == FileCategory.Other ? "Muted" : "Kind" + c);

    public static BitmapSource Bitmap(byte[] bgra, int width, int height, double dpi = 96)
    {
        var b = BitmapSource.Create(width, height, dpi, dpi, PixelFormats.Bgra32, null, bgra, width * 4);
        b.Freeze();
        return b;
    }

    public static StackPanel IconText(string icon, string text, double size = 16) => new()
    {
        Orientation = Orientation.Horizontal,
        Children = { new Icon { Kind = icon, Size = size, Margin = new Thickness(0, 0, 8, 0) }, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } }
    };

    public static MenuItem Item(string icon, string text, Action run, bool enabled = true)
    {
        var m = new MenuItem { Header = text, Tag = icon, IsEnabled = enabled };
        m.Click += (_, _) => run();
        return m;
    }

    public static bool Animate => Hub.Store.Animations && SystemParameters.ClientAreaAnimation;
}

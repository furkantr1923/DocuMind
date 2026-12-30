using System.IO;
using System.Windows;
using System.Windows.Controls;
using DocuMind.App.Services;
using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using DocuMind.Core.Pdf;

namespace DocuMind.App.Viewers;

/// <summary>Base of everything that can live in a document tab.</summary>
public abstract class DocumentView : UserControl
{
    private bool _modified;

    /// <summary>Path of the original file; null for a new document that was never saved.</summary>
    public string? FilePath { get; protected set; }
    public virtual string Title => FilePath is null ? NewTitle : Path.GetFileName(FilePath);
    protected virtual string NewTitle => "Yeni belge";
    public abstract FileCategory Category { get; }
    public virtual bool CanSave => false;
    public virtual bool CanPrint => true;
    public virtual bool CanExportPdf => FilePath is not null;

    public bool IsModified
    {
        get => _modified;
        protected set
        {
            if (_modified == value) return;
            _modified = value;
            StateChanged?.Invoke();
        }
    }

    public event Action? StateChanged;
    protected void RaiseStateChanged() => StateChanged?.Invoke();

    /// <summary>Loads the document; throws when it cannot be opened, in which case no tab is created.</summary>
    public abstract Task LoadAsync(string path);

    protected virtual string SaveFilter => "";
    protected virtual string SaveExtension => FilePath is null ? "" : Path.GetExtension(FilePath);

    /// <summary>Writes to the given path. Called on the interface thread behind the busy panel.</summary>
    protected virtual Task WriteAsync(string path) => Task.CompletedTask;

    /// <summary>True when "Save" may write to the original file at all (old formats and restricted files may not).</summary>
    protected virtual bool CanOverwrite => FilePath is not null && string.Equals(Path.GetExtension(FilePath), SaveExtension, StringComparison.OrdinalIgnoreCase);

    private bool _overwriteApproved;

    public async Task<bool> SaveAsync()
    {
        if (!CanSave) return false;
        if (!CanOverwrite) return await SaveAsAsync();
        // The first write to an existing file is always confirmed.
        if (!_overwriteApproved && !Controls.Ask.Confirm("Özgün dosya değiştirilsin mi?", $"“{Path.GetFileName(FilePath)}” dosyasının üzerine yazılacak. Özgün dosyayı korumak için “Farklı kaydet”i kullanın.", "Üzerine yaz")) return false;
        _overwriteApproved = true;
        return await WriteTo(FilePath!);
    }

    public async Task<bool> SaveAsAsync()
    {
        if (!CanSave) return false;
        var name = Path.ChangeExtension(FilePath is null ? NewTitle : Path.GetFileName(FilePath), SaveExtension);
        var folder = FilePath is null ? Ui.OutputFolder() : Path.GetDirectoryName(FilePath)!;
        var target = Ui.PickSave("Farklı kaydet", Path.Combine(folder, name), SaveFilter);
        return target is not null && await WriteTo(target);
    }

    public async Task<bool> WriteTo(string target)
    {
        var ok = await Ui.Run("Kaydediliyor", async (_, _) => await WriteAsync(target));
        if (!ok) return false;
        if (FilePath is null || !SafePaths.Same(FilePath, target)) _overwriteApproved = true; // the user just created this file
        FilePath = target;
        IsModified = false;
        RaiseStateChanged();
        Hub.Store.AddRecent(target);
        Ui.Saved($"Kaydedildi: {Path.GetFileName(target)}", target);
        return true;
    }

    /// <summary>A PDF of the current state, including unsaved changes. The caller deletes temporary files.</summary>
    public virtual async Task<PdfSource> ToPdfAsync(CancellationToken ct)
    {
        var source = await SnapshotAsync();
        var pdf = TempFiles.NewFile(".pdf");
        await Task.Run(() => Hub.Converter.ToPdf(source, pdf, null, ct), ct);
        return new PdfSource(pdf);
    }

    /// <summary>File that holds the current state: the original when nothing changed, otherwise a temporary copy.</summary>
    protected virtual async Task<string> SnapshotAsync()
    {
        if (!IsModified && FilePath is not null) return FilePath;
        var temp = TempFiles.NewFile(SaveExtension);
        await WriteAsync(temp);
        return temp;
    }

    /// <summary>Plain text for summaries, including unsaved changes.</summary>
    public virtual async Task<string> GetTextAsync()
    {
        var file = await SnapshotAsync();
        return await Task.Run(() => Core.Conversion.DocumentText.Extract(file, null, Hub.Engines));
    }

    public virtual void Print() => _ = PrintAsync();

    private async Task PrintAsync()
    {
        PdfSource? pdf = null;
        if (await Ui.Run("Yazdırma hazırlanıyor", async (_, ct) => pdf = await ToPdfAsync(ct)) && pdf is not null)
            await Printing.PrintAsync(pdf, Title);
    }

    /// <summary>Releases files and memory when the tab closes.</summary>
    public virtual void Close() { }

    // ---- layout helpers shared by the viewers ----
    protected static Border Toolbar(params UIElement[] items)
    {
        var p = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items) p.Children.Add(i);
        return new Border { Child = p, Background = Ui.Brush("Panel"), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 5, 10, 5) };
    }

    protected static Border Divider() => new() { Width = 1, Background = Ui.Brush("Line"), Margin = new Thickness(6, 7, 6, 7) };

    protected static Button Tool(string icon, string tip, Action click, string? text = null)
    {
        var b = new Button { Content = text is null ? new Controls.Icon { Kind = icon, Size = 17 } : Ui.IconText(icon, text), ToolTip = tip, Style = Ui.Style(text is null ? "IconBtn" : "Ghost"), Height = 34 };
        System.Windows.Automation.AutomationProperties.SetName(b, text ?? tip);
        b.Click += (_, _) => click();
        return b;
    }

    protected static Border Notice(string text, string icon = "Info")
    {
        var close = new Button { Style = Ui.Style("IconBtn"), Width = 26, Height = 26, Content = new Controls.Icon { Kind = "Close", Size = 13 }, ToolTip = "Kapat" };
        DockPanel.SetDock(close, Dock.Right);
        var dock = new DockPanel { Children = { close, new Controls.Icon { Kind = icon, Size = 16, Foreground = Ui.Brush("Accent"), Margin = new Thickness(0, 0, 10, 0) }, new TextBlock { Text = text, Style = Ui.Style("Body"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center } } };
        DockPanel.SetDock(dock.Children[1], Dock.Left);
        var b = new Border { Child = dock, Background = Ui.Brush("Raised"), Padding = new Thickness(14, 5, 8, 5) };
        close.Click += (_, _) => b.Visibility = Visibility.Collapsed;
        return b;
    }
}
